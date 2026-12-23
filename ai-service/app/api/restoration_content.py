"""Internal HTTP API endpoints for Phase 17 content understanding, OCR evaluation, and opt-in restoration."""

from __future__ import annotations

import io
import logging
from typing import Any

import numpy as np
from fastapi import APIRouter, Depends, HTTPException, status
from PIL import Image
from pydantic import BaseModel, Field

from app.config import get_settings
from app.restoration_content import (
    ContentIntelligenceResult,
    OcrLanguageEvaluationReport,
    Phase17BenchmarkReport,
    RestorationDerivativeReport,
    RestorationSettings,
    analyze_content_intelligence,
    apply_opt_in_restoration,
    evaluate_ocr_language_support,
    run_phase17_benchmark,
)
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/restoration", tags=["Restoration & Content Understanding"])


class ContentFragmentInput(BaseModel):
    """Fragment feature summary + optional cutout/mask keys for degraded region scanning."""

    fragment_id: str
    fragment_code: str
    image_storage_key: str | None = None
    mask_storage_key: str | None = None
    width: int = 0
    height: int = 0
    visual: dict[str, Any] = Field(default_factory=dict)
    geometry: dict[str, Any] = Field(default_factory=dict)
    ocr: dict[str, Any] | None = None


class AnalyzeContentApiRequest(BaseModel):
    """Run non-blocking content suggestion, table/diagram continuity, and degraded region detection."""

    fragments: list[ContentFragmentInput] = Field(default_factory=list)
    scan_degraded_regions: bool = True


class ApplyRestorationApiRequest(BaseModel):
    """Apply explicit opt-in restoration producing a separately labeled image and generated-region mask."""

    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    source_version_id: str = Field(..., min_length=1)
    target_version_id: str = Field(..., min_length=1)
    original_output_storage_key: str = Field(..., min_length=1)
    settings: RestorationSettings


class ApplyRestorationApiResponse(BaseModel):
    """Persisted derivative & generated-region mask storage keys alongside provenance report."""

    restoration_output_storage_key: str
    restoration_mask_storage_key: str
    report: RestorationDerivativeReport


@router.post("/analyze-content", response_model=ContentIntelligenceResult)
def analyze_content(
    request: AnalyzeContentApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> ContentIntelligenceResult:
    """Analyze advisory document type, table/diagram continuity, and degraded regions needing review."""
    max_frags = get_settings().max_fragments_per_job
    if len(request.fragments) > max_frags:
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail={
                "errorCode": "RESOURCE_LIMIT_EXCEEDED",
                "message": f"Fragment count {len(request.fragments)} exceeds configured limit of {max_frags}.",
            },
        )

    images_with_masks: list[tuple[str, str, np.ndarray, np.ndarray | None]] = []
    if request.scan_degraded_regions:
        for frag in request.fragments:
            if not frag.image_storage_key:
                continue
            try:
                img_bytes = storage.get_object_bytes(frag.image_storage_key)
                with Image.open(io.BytesIO(img_bytes)) as im:
                    rgba = np.array(im.convert("RGBA"), dtype=np.uint8)
                rgb = rgba[:, :, :3].copy()
                mask = np.where(rgba[:, :, 3] >= 128, np.uint8(255), np.uint8(0))
                if frag.mask_storage_key:
                    m_bytes = storage.get_object_bytes(frag.mask_storage_key)
                    with Image.open(io.BytesIO(m_bytes)) as mim:
                        m_gray = np.array(mim.convert("L"), dtype=np.uint8)
                    mask = np.where(m_gray >= 128, np.uint8(255), np.uint8(0))
                images_with_masks.append((frag.fragment_id, frag.fragment_code, rgb, mask))
            except Exception as exc:
                logger.warning("Skipping image degradation scan for fragment %s: %s", frag.fragment_id, exc)

    frag_dicts = [f.model_dump() for f in request.fragments]
    return analyze_content_intelligence(frag_dicts, images_with_masks=images_with_masks)


@router.post("/apply", response_model=ApplyRestorationApiResponse)
def apply_restoration(
    request: ApplyRestorationApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> ApplyRestorationApiResponse:
    """Create separately labeled opt-in restored derivative + pixel mask without altering original."""
    if not request.settings.enable_restoration or not request.settings.explicit_user_consent:
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail="Explicit user consent (enable_restoration=true and explicit_user_consent=true) is required.",
        )

    try:
        orig_bytes = storage.get_object_bytes(request.original_output_storage_key)
    except Exception as exc:
        raise HTTPException(
            status_code=status.HTTP_404_NOT_FOUND,
            detail=f"Original composite '{request.original_output_storage_key}' not found in storage.",
        ) from exc

    bundle = apply_opt_in_restoration(
        original_png_bytes=orig_bytes,
        source_version_id=request.source_version_id,
        settings=request.settings,
    )

    prefix = f"projects/{request.project_id}/pages/{request.page_id}/reconstructions/{request.target_version_id}"
    restored_key = f"{prefix}/restoration_derivative.png"
    mask_key = f"{prefix}/restoration_mask.png"
    storage.put_object_bytes(restored_key, bundle.restored_png_bytes, "image/png")
    storage.put_object_bytes(mask_key, bundle.mask_png_bytes, "image/png")

    logger.info(
        "Created opt-in restoration derivative target=%s regions=%d pixels=%d",
        request.target_version_id,
        len(bundle.report.generated_regions),
        bundle.report.generated_pixel_count,
    )
    return ApplyRestorationApiResponse(
        restoration_output_storage_key=restored_key,
        restoration_mask_storage_key=mask_key,
        report=bundle.report,
    )


@router.get("/ocr-evaluation", response_model=OcrLanguageEvaluationReport)
def get_ocr_evaluation() -> OcrLanguageEvaluationReport:
    """Return measured multilingual and handwriting OCR capability evaluation results."""
    return evaluate_ocr_language_support()


@router.get("/benchmark", response_model=Phase17BenchmarkReport)
def get_phase17_benchmark() -> Phase17BenchmarkReport:
    """Run Phase 17 damaged-edge & structural continuity benchmark vs Phase 14 baseline."""
    return run_phase17_benchmark()
