"""Internal HTTP API endpoints for Phase 7 fragment segmentation, split, merge, and mask edit."""

from __future__ import annotations

import logging
import uuid

from fastapi import APIRouter, Depends, HTTPException, status
from pydantic import BaseModel, Field

from app.segmentation import (
    SegmentationConfig,
    extract_single_polygon_fragment,
    merge_fragment_polygons,
    segment_working_image,
    split_fragment_by_cut_line,
)
from app.segmentation.models import SegmentedFragmentMetadata
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/segmentation", tags=["Segmentation"])


class DetectFragmentsApiRequest(BaseModel):
    """Detect fragments on a working (or original fallback) upload image stored in MinIO."""

    upload_id: str = Field(..., min_length=1)
    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    working_storage_key: str = Field(..., min_length=1)
    config: SegmentationConfig = Field(default_factory=SegmentationConfig)


class StoredFragmentArtifact(BaseModel):
    """Persisted crop/mask MinIO keys paired with geometry metadata."""

    artifact_id: str
    image_storage_key: str
    mask_storage_key: str
    metadata: SegmentedFragmentMetadata


class DetectFragmentsApiResponse(BaseModel):
    """Segmentation batch detection output with overlay preview key."""

    upload_id: str
    project_id: str
    page_id: str
    algorithm_version: str
    working_width: int
    working_height: int
    background_type: str
    overlay_storage_key: str
    fragments: list[StoredFragmentArtifact]
    processing_ms: float


class ExtractPolygonApiRequest(BaseModel):
    """Re-extract fragment cutout and mask from a manually corrected polygon."""

    upload_id: str = Field(..., min_length=1)
    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    working_storage_key: str = Field(..., min_length=1)
    polygon: list[list[float]]
    padding_px: int = Field(default=8, ge=0, le=64)


class SplitFragmentApiRequest(BaseModel):
    """Split a fragment mask along a straight cut line into 2 separated pieces."""

    upload_id: str = Field(..., min_length=1)
    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    working_storage_key: str = Field(..., min_length=1)
    polygon: list[list[float]]
    cut_start: list[float] = Field(..., min_length=2, max_length=2)
    cut_end: list[float] = Field(..., min_length=2, max_length=2)
    minimum_fragment_area: int = Field(default=200, ge=64)
    padding_px: int = Field(default=8, ge=0, le=64)


class SplitFragmentApiResponse(BaseModel):
    """Extracted child fragments from a split operation."""

    fragments: list[StoredFragmentArtifact]


class MergeFragmentsApiRequest(BaseModel):
    """Merge 2+ fragment polygons on the same upload into a single fragment."""

    upload_id: str = Field(..., min_length=1)
    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    working_storage_key: str = Field(..., min_length=1)
    polygons: list[list[list[float]]] = Field(..., min_length=2)
    padding_px: int = Field(default=8, ge=0, le=64)


def _fetch_working_bytes(storage: ObjectStorageProtocol, key: str) -> bytes:
    try:
        return storage.get_object_bytes(key)
    except Exception as exc:
        logger.warning("Failed to fetch working image key=%s: %s", key, exc)
        raise HTTPException(
            status_code=status.HTTP_404_NOT_FOUND,
            detail=f"Working image '{key}' could not be retrieved from storage.",
        ) from exc


def _store_fragment_artifacts(
    storage: ObjectStorageProtocol,
    project_id: str,
    page_id: str,
    crop_bytes: bytes,
    mask_bytes: bytes,
    metadata: SegmentedFragmentMetadata,
) -> StoredFragmentArtifact:
    artifact_id = str(uuid.uuid4())
    prefix = f"projects/{project_id}/pages/{page_id}/fragments/{artifact_id}"
    image_key = f"{prefix}/cutout.png"
    mask_key = f"{prefix}/mask.png"
    storage.put_object_bytes(image_key, crop_bytes, "image/png")
    storage.put_object_bytes(mask_key, mask_bytes, "image/png")
    return StoredFragmentArtifact(
        artifact_id=artifact_id,
        image_storage_key=image_key,
        mask_storage_key=mask_key,
        metadata=metadata,
    )


@router.post("/detect", response_model=DetectFragmentsApiResponse)
def detect_fragments(
    request: DetectFragmentsApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> DetectFragmentsApiResponse:
    """Detect fragments on a preprocessed upload image and store cutouts, masks, and preview."""
    raw = _fetch_working_bytes(storage, request.working_storage_key)
    try:
        output = segment_working_image(raw, request.config)
    except ValueError as exc:
        raise HTTPException(status_code=status.HTTP_422_UNPROCESSABLE_ENTITY, detail=str(exc)) from exc

    overlay_key = f"projects/{request.project_id}/uploads/{request.upload_id}/segmentation/overlay.png"
    storage.put_object_bytes(overlay_key, output.overlay_png_bytes, "image/png")

    stored = [
        _store_fragment_artifacts(
            storage,
            request.project_id,
            request.page_id,
            item.crop_rgba_png_bytes,
            item.mask_png_bytes,
            item.metadata,
        )
        for item in output.fragments
    ]

    logger.info(
        "Segmented uploadId=%s mode=%s count=%d ms=%.1f",
        request.upload_id,
        request.config.upload_type,
        len(stored),
        output.processing_ms,
    )

    return DetectFragmentsApiResponse(
        upload_id=request.upload_id,
        project_id=request.project_id,
        page_id=request.page_id,
        algorithm_version=output.algorithm_version,
        working_width=output.working_width,
        working_height=output.working_height,
        background_type=output.background_type,
        overlay_storage_key=overlay_key,
        fragments=stored,
        processing_ms=output.processing_ms,
    )


@router.post("/extract-polygon", response_model=StoredFragmentArtifact)
def extract_corrected_polygon(
    request: ExtractPolygonApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> StoredFragmentArtifact:
    """Re-rasterize cutout and mask PNGs from a manually edited boundary polygon."""
    raw = _fetch_working_bytes(storage, request.working_storage_key)
    try:
        extracted = extract_single_polygon_fragment(raw, request.polygon, padding_px=request.padding_px)
    except ValueError as exc:
        raise HTTPException(status_code=status.HTTP_422_UNPROCESSABLE_ENTITY, detail=str(exc)) from exc

    return _store_fragment_artifacts(
        storage,
        request.project_id,
        request.page_id,
        extracted.crop_rgba_png_bytes,
        extracted.mask_png_bytes,
        extracted.metadata,
    )


@router.post("/split", response_model=SplitFragmentApiResponse)
def split_fragment(
    request: SplitFragmentApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> SplitFragmentApiResponse:
    """Split a fragment boundary along a cut line and store two new cutout + mask pairs."""
    raw = _fetch_working_bytes(storage, request.working_storage_key)
    try:
        parts = split_fragment_by_cut_line(
            raw,
            request.polygon,
            request.cut_start,
            request.cut_end,
            minimum_fragment_area=request.minimum_fragment_area,
            padding_px=request.padding_px,
        )
    except ValueError as exc:
        raise HTTPException(status_code=status.HTTP_422_UNPROCESSABLE_ENTITY, detail=str(exc)) from exc

    stored = [
        _store_fragment_artifacts(
            storage,
            request.project_id,
            request.page_id,
            part.crop_rgba_png_bytes,
            part.mask_png_bytes,
            part.metadata,
        )
        for part in parts
    ]
    return SplitFragmentApiResponse(fragments=stored)


@router.post("/merge", response_model=StoredFragmentArtifact)
def merge_fragments(
    request: MergeFragmentsApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> StoredFragmentArtifact:
    """Merge 2+ fragment polygons on the same upload into one unified fragment."""
    raw = _fetch_working_bytes(storage, request.working_storage_key)
    try:
        merged = merge_fragment_polygons(raw, request.polygons, padding_px=request.padding_px)
    except ValueError as exc:
        raise HTTPException(status_code=status.HTTP_422_UNPROCESSABLE_ENTITY, detail=str(exc)) from exc

    return _store_fragment_artifacts(
        storage,
        request.project_id,
        request.page_id,
        merged.crop_rgba_png_bytes,
        merged.mask_png_bytes,
        merged.metadata,
    )
