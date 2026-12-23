"""Internal HTTP API endpoints for Phase 13 enhancement and multi-page export."""

from __future__ import annotations

import logging

from fastapi import APIRouter, Depends, HTTPException, status
from pydantic import BaseModel, Field

from app.enhancement_export import (
    EnhancementReport,
    EnhancementSettings,
    ExportPackageResult,
    ExportPageInput,
    ExportSettings,
    build_export_package,
    enhance_reconstruction_image,
)
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1", tags=["Enhancement & Export"])


class EnhanceVersionApiRequest(BaseModel):
    """Apply conventional cleanup (and optional opt-in AI fill) to an original composite PNG."""

    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    source_version_id: str = Field(..., min_length=1)
    target_version_id: str = Field(..., min_length=1)
    original_output_storage_key: str = Field(..., min_length=1)
    source_composite_storage_key: str | None = None
    settings: EnhancementSettings = Field(default_factory=EnhancementSettings)


class EnhanceVersionApiResponse(BaseModel):
    """Persisted separate derivative storage keys and enhancement provenance."""

    enhanced_output_storage_key: str
    ai_fill_output_storage_key: str | None = None
    report: EnhancementReport


class GenerateExportApiRequest(BaseModel):
    """Generate PNG, JPG, or multi-page PDF export from immutable page reconstruction versions."""

    project_id: str = Field(..., min_length=1)
    export_id: str = Field(..., min_length=1)
    pages: list[ExportPageInput] = Field(..., min_length=1)
    settings: ExportSettings = Field(default_factory=ExportSettings)


@router.post("/enhancement/enhance", response_model=EnhanceVersionApiResponse)
def enhance_version(
    request: EnhanceVersionApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> EnhanceVersionApiResponse:
    """Download authoritative original PNG, create enhanced copy (+ opt-in AI fill), and upload separately."""
    source_key = request.source_composite_storage_key or request.original_output_storage_key
    try:
        orig_bytes = storage.get_object_bytes(source_key)
    except Exception as exc:
        raise HTTPException(
            status_code=status.HTTP_404_NOT_FOUND,
            detail=f"Original composite '{source_key}' not found in storage.",
        ) from exc

    bundle = enhance_reconstruction_image(
        original_png_bytes=orig_bytes,
        source_version_id=request.source_version_id,
        settings=request.settings,
    )

    prefix = f"projects/{request.project_id}/pages/{request.page_id}/reconstructions/{request.target_version_id}"
    enh_key = f"{prefix}/enhanced_derivative.png"
    storage.put_object_bytes(enh_key, bundle.enhanced_png_bytes, "image/png")

    ai_fill_key: str | None = None
    if bundle.ai_fill_png_bytes is not None:
        ai_fill_key = f"{prefix}/ai_fill_derivative.png"
        storage.put_object_bytes(ai_fill_key, bundle.ai_fill_png_bytes, "image/png")

    logger.info(
        "Generated enhanced derivative target=%s source=%s ai_fill=%s ms=%.1f",
        request.target_version_id,
        request.source_version_id,
        bundle.report.ai_fill_enabled,
        bundle.report.processing_ms,
    )
    return EnhanceVersionApiResponse(
        enhanced_output_storage_key=enh_key,
        ai_fill_output_storage_key=ai_fill_key,
        report=bundle.report,
    )


@router.post("/exports/generate", response_model=ExportPackageResult)
def generate_export(
    request: GenerateExportApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> ExportPackageResult:
    """Render and package PNG, JPG, or multi-page PDF without modifying source reconstruction files."""
    loaded_images: dict[str, bytes] = {}
    for p in request.pages:
        if p.image_storage_key in loaded_images:
            continue
        try:
            loaded_images[p.image_storage_key] = storage.get_object_bytes(p.image_storage_key)
        except Exception as exc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Source version image '{p.image_storage_key}' not found in storage.",
            ) from exc

    bundle = build_export_package(
        project_id=request.project_id,
        export_id=request.export_id,
        pages_input=request.pages,
        loaded_images=loaded_images,
        settings=request.settings,
    )
    storage.put_object_bytes(bundle.result.output_storage_key, bundle.file_bytes, bundle.result.content_type)

    logger.info(
        "Generated export id=%s format=%s type=%s pages=%d size=%d ms=%.1f",
        request.export_id,
        bundle.result.format,
        bundle.result.output_type,
        bundle.result.page_count,
        bundle.result.file_size_bytes,
        bundle.result.processing_ms,
    )
    return bundle.result
