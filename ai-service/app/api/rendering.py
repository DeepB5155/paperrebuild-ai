"""Internal HTTP API endpoint for Phase 11 original-pixel rendering and validation."""

from __future__ import annotations

import logging

from fastapi import APIRouter, Depends, HTTPException, status
from pydantic import BaseModel, Field

from app.rendering import (
    OriginalPixelRenderReport,
    RenderCanvasSpec,
    RenderConfig,
    RenderFragmentInput,
    RenderUnplacedInput,
    render_original_pixel_composite,
)
from app.rendering.models import AssemblyStepFrame
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/rendering", tags=["Rendering"])


class RenderOriginalApiRequest(BaseModel):
    """Composite fragment original pixels from MinIO into an immutable version artifact."""

    project_id: str = Field(..., min_length=1)
    page_id: str = Field(..., min_length=1)
    version_id: str = Field(..., min_length=1)
    placements: list[RenderFragmentInput] = Field(..., min_length=1)
    unplaced_fragments: list[RenderUnplacedInput] = Field(default_factory=list)
    canvas: RenderCanvasSpec
    config: RenderConfig = Field(default_factory=RenderConfig)


class RenderOriginalApiResponse(BaseModel):
    """Persisted storage keys plus deterministic validation & provenance report."""

    original_output_storage_key: str
    preview_output_storage_key: str
    seamless_output_storage_key: str | None = None
    report: OriginalPixelRenderReport


@router.post("/original", response_model=RenderOriginalApiResponse)
def render_original(
    request: RenderOriginalApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> RenderOriginalApiResponse:
    """Download fragment cutouts/masks, render original-pixel composite, validate, and upload PNGs."""
    loaded_assets: dict[str, tuple[bytes, bytes | None]] = {}
    for p in request.placements:
        if p.fragment_id in loaded_assets:
            continue
        try:
            img_bytes = storage.get_object_bytes(p.image_storage_key)
        except Exception as exc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Fragment image '{p.image_storage_key}' not found in storage.",
            ) from exc

        mask_bytes: bytes | None = None
        if p.mask_storage_key:
            try:
                mask_bytes = storage.get_object_bytes(p.mask_storage_key)
            except Exception:
                mask_bytes = None
        loaded_assets[p.fragment_id] = (img_bytes, mask_bytes)

    bundle = render_original_pixel_composite(
        placements=request.placements,
        unplaced=request.unplaced_fragments,
        canvas=request.canvas,
        loaded_assets=loaded_assets,
        config=request.config,
    )

    base_prefix = f"projects/{request.project_id}/pages/{request.page_id}/reconstructions/{request.version_id}"
    orig_key = f"{base_prefix}/original_composite.png"
    prev_key = f"{base_prefix}/diagnostics_preview.png"

    storage.put_object_bytes(orig_key, bundle.original_png_bytes, "image/png")
    storage.put_object_bytes(prev_key, bundle.preview_png_bytes, "image/png")

    seamless_key: str | None = None
    if bundle.seamless_png_bytes is not None:
        seamless_key = f"{base_prefix}/seamless_composite.png"
        storage.put_object_bytes(seamless_key, bundle.seamless_png_bytes, "image/png")

    stored_steps: list[AssemblyStepFrame] = []
    for idx, (stage_name, title, desc, png_bytes, metrics) in enumerate(bundle.assembly_step_frames):
        step_key = f"{base_prefix}/assembly_steps/step_{idx:02d}.png"
        storage.put_object_bytes(step_key, png_bytes, "image/png")
        stored_steps.append(
            AssemblyStepFrame(
                step_index=idx,
                stage=stage_name,
                title=title,
                description=desc,
                image_storage_key=step_key,
                metrics=metrics,
            )
        )
    if stored_steps:
        bundle.report.assembly_steps = stored_steps

    logger.info(
        "Rendered original composite version=%s size=%dx%d visible=%d overlaps=%d sha=%s ms=%.1f",
        request.version_id,
        bundle.report.canvas_width,
        bundle.report.canvas_height,
        bundle.report.validation_report.visible_fragment_pixels,
        bundle.report.validation_report.overlap_pixel_count,
        bundle.report.output_sha256[:12],
        bundle.report.processing_ms,
    )
    return RenderOriginalApiResponse(
        original_output_storage_key=orig_key,
        preview_output_storage_key=prev_key,
        seamless_output_storage_key=seamless_key,
        report=bundle.report,
    )
