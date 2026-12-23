"""Phase 11 original-pixel reconstruction compositor, provenance tracker, and validator."""

from app.rendering.compositor import (
    RenderCompositeBundle,
    build_canvas_affine_2x3,
    render_original_pixel_composite,
    trace_canvas_pixel,
)
from app.rendering.models import (
    COORDINATE_CONVENTION,
    RENDERER_VERSION,
    FragmentProvenanceRecord,
    OriginalPixelRenderReport,
    OverlapConflictItem,
    PixelProvenanceSummary,
    RenderCanvasSpec,
    RenderConfig,
    RenderFragmentInput,
    RenderUnplacedInput,
    RenderValidationReport,
    ValidationCheckItem,
)

__all__ = [
    "COORDINATE_CONVENTION",
    "RENDERER_VERSION",
    "FragmentProvenanceRecord",
    "OriginalPixelRenderReport",
    "OverlapConflictItem",
    "PixelProvenanceSummary",
    "RenderCanvasSpec",
    "RenderCompositeBundle",
    "RenderConfig",
    "RenderFragmentInput",
    "RenderUnplacedInput",
    "RenderValidationReport",
    "ValidationCheckItem",
    "build_canvas_affine_2x3",
    "render_original_pixel_composite",
    "trace_canvas_pixel",
]
