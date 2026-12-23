"""Internal HTTP API endpoint for Phase 8 fragment feature extraction and OCR."""

from __future__ import annotations

import logging

from fastapi import APIRouter, Depends, HTTPException, status
from pydantic import BaseModel, Field

from app.feature_extraction import FragmentFeatureReport, extract_fragment_features
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/features", tags=["Features"])


class ExtractFeaturesApiRequest(BaseModel):
    """Extract masked geometry, edge, visual, and OCR features for one segmented fragment."""

    fragment_id: str = Field(..., min_length=1)
    fragment_code: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    project_id: str = Field(..., min_length=1)
    image_storage_key: str = Field(..., min_length=1)
    mask_storage_key: str | None = None
    ocr_enabled: bool = True
    script: str = "latin"


class ExtractFeaturesApiResponse(BaseModel):
    """Persisted debug overlay key plus full versioned feature & OCR payload."""

    debug_overlay_storage_key: str
    report: FragmentFeatureReport


@router.post("/extract", response_model=ExtractFeaturesApiResponse)
def extract_features(
    request: ExtractFeaturesApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> ExtractFeaturesApiResponse:
    """Download cutout + mask PNG from MinIO, extract versioned features, and save debug image."""
    try:
        cutout_bytes = storage.get_object_bytes(request.image_storage_key)
    except Exception as exc:
        raise HTTPException(
            status_code=status.HTTP_404_NOT_FOUND,
            detail=f"Fragment image '{request.image_storage_key}' not found in storage.",
        ) from exc

    mask_bytes: bytes | None = None
    if request.mask_storage_key:
        try:
            mask_bytes = storage.get_object_bytes(request.mask_storage_key)
        except Exception:
            mask_bytes = None

    output = extract_fragment_features(
        fragment_id=request.fragment_id,
        fragment_code=request.fragment_code,
        cutout_png_bytes=cutout_bytes,
        mask_png_bytes=mask_bytes,
        ocr_enabled=request.ocr_enabled,
        script=request.script,
    )

    debug_key = (
        f"projects/{request.project_id}/pages/{request.page_id}"
        f"/fragments/{request.fragment_id}/features/v1/debug_overlay.png"
    )
    storage.put_object_bytes(debug_key, output.debug_overlay_png_bytes, "image/png")

    logger.info(
        "Extracted features fragment=%s code=%s version=%s ocr=%s(%d boxes) ms=%.1f",
        request.fragment_id,
        request.fragment_code,
        output.report.feature_version,
        output.report.ocr.status,
        output.report.ocr.box_count,
        output.report.processing_ms,
    )
    return ExtractFeaturesApiResponse(
        debug_overlay_storage_key=debug_key,
        report=output.report,
    )
