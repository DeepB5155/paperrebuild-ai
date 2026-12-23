"""Internal HTTP API endpoints for Phase 6 image preprocessing and quality assessment."""

from __future__ import annotations

import logging

from fastapi import APIRouter, Depends, HTTPException, status
from pydantic import BaseModel, Field

from app.preprocessing import (
    CoordinateTransform,
    PreprocessingConfig,
    QualityReport,
    preprocess_image_bytes,
)
from app.preprocessing.perspective import apply_homography_point
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/preprocessing", tags=["Preprocessing"])


class AnalyzeUploadRequest(BaseModel):
    """Request to inspect and preprocess an immutable uploaded image in MinIO."""

    upload_id: str = Field(..., min_length=1)
    project_id: str = Field(..., min_length=1)
    storage_key: str = Field(..., min_length=1)
    expected_sha256: str | None = None
    config: PreprocessingConfig = Field(default_factory=PreprocessingConfig)


class AnalyzeUploadResponse(BaseModel):
    """Response carrying derived MinIO keys, checksums, warnings, and coordinate transform."""

    upload_id: str
    project_id: str
    source_storage_key: str
    working_storage_key: str
    preview_storage_key: str
    thumbnail_storage_key: str
    working_sha256: str
    report: QualityReport


class MapPointRequest(BaseModel):
    """Map an (x, y) point between working and original image coordinate frames."""

    coordinate_transform: CoordinateTransform
    direction: str = Field(default="working_to_original", pattern="^(working_to_original|original_to_working)$")
    x: float
    y: float


class MapPointResponse(BaseModel):
    """Mapped 2D coordinate in target image frame."""

    x: float
    y: float


def run_analyze_for_storage(
    request: AnalyzeUploadRequest,
    storage: ObjectStorageProtocol,
) -> AnalyzeUploadResponse:
    """Shared execution path used by both HTTP API and Redis background worker."""
    try:
        raw_bytes = storage.get_object_bytes(request.storage_key)
    except Exception as exc:
        logger.warning("Failed to fetch source object key=%s: %s", request.storage_key, exc)
        raise HTTPException(
            status_code=status.HTTP_404_NOT_FOUND,
            detail=f"Source object '{request.storage_key}' could not be retrieved from storage.",
        ) from exc

    try:
        output = preprocess_image_bytes(raw_bytes, request.config)
    except ValueError as exc:
        raise HTTPException(
            status_code=status.HTTP_422_UNPROCESSABLE_ENTITY,
            detail=str(exc),
        ) from exc

    if request.expected_sha256 and output.report.source_sha256.lower() != request.expected_sha256.lower():
        raise HTTPException(
            status_code=status.HTTP_409_CONFLICT,
            detail="Source object SHA-256 mismatch detected; preprocessing aborted to protect data integrity.",
        )

    base_prefix = f"projects/{request.project_id}/uploads/{request.upload_id}/preprocessed/v1"
    working_key = f"{base_prefix}/working.png"
    preview_key = f"{base_prefix}/preview.png"
    thumbnail_key = f"{base_prefix}/thumbnail.png"

    # Never overwrite request.storage_key; write only under derived /preprocessed/ prefix.
    storage.put_object_bytes(working_key, output.working_png_bytes, "image/png")
    storage.put_object_bytes(preview_key, output.preview_png_bytes, "image/png")
    storage.put_object_bytes(thumbnail_key, output.thumbnail_png_bytes, "image/png")

    logger.info(
        "Preprocessed uploadId=%s score=%.1f status=%s warnings=%d",
        request.upload_id,
        output.report.metrics.quality_score,
        output.report.metrics.quality_status,
        len(output.report.warnings),
    )

    return AnalyzeUploadResponse(
        upload_id=request.upload_id,
        project_id=request.project_id,
        source_storage_key=request.storage_key,
        working_storage_key=working_key,
        preview_storage_key=preview_key,
        thumbnail_storage_key=thumbnail_key,
        working_sha256=output.working_sha256,
        report=output.report,
    )


@router.post("/analyze", response_model=AnalyzeUploadResponse)
def analyze_upload(
    request: AnalyzeUploadRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> AnalyzeUploadResponse:
    """Decode original image from MinIO, build working copy + previews, and assess quality."""
    return run_analyze_for_storage(request, storage)


@router.post("/map-coordinates", response_model=MapPointResponse)
def map_coordinates(request: MapPointRequest) -> MapPointResponse:
    """Transform a point between working and original coordinate frames."""
    matrix = (
        request.coordinate_transform.working_to_original_matrix
        if request.direction == "working_to_original"
        else request.coordinate_transform.original_to_working_matrix
    )
    tx, ty = apply_homography_point(matrix, request.x, request.y)
    return MapPointResponse(x=round(tx, 4), y=round(ty, 4))
