"""Data models and coordinate convention definitions for Phase 11 rendering and validation."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field

RENDERER_VERSION = "1.0.0"
COORDINATE_CONVENTION = (
    "top_left_origin_plus_x_right_plus_y_down; "
    "canvas_xy = scale * R(rotation_deg_cw) * local_xy + [x, y]; "
    "raster_xy = (canvas_xy - [min_x, min_y]) * render_scale"
)


class RenderConfig(BaseModel):
    """Deterministic original-pixel compositing and validation thresholds."""

    max_render_dimension_px: int = Field(default=4096, ge=256, le=12000)
    interpolation: Literal["nearest", "bilinear"] = "nearest"
    overlap_error_ratio_threshold: float = Field(default=0.05, ge=0.0, le=1.0)
    low_confidence_threshold: float = Field(default=0.65, ge=0.0, le=1.0)
    seamless_mode: bool = False
    seam_refine_px: int = Field(default=6, ge=0, le=20)
    equalize_exposure: bool = True
    feather_radius_px: float = Field(default=2.5, ge=0.0, le=12.0)
    bridge_micro_gaps_px: int = Field(default=6, ge=0, le=16)
    crop_to_content: bool = False
    auto_upright: bool = False
    stitch_components: bool = False


class RenderFragmentInput(BaseModel):
    """Single fragment source asset metadata plus stored rigid placement transform."""

    fragment_id: str = Field(..., min_length=1)
    fragment_code: str = Field(..., min_length=1)
    source_upload_id: str = Field(..., min_length=1)
    source_upload_checksum: str = Field(..., min_length=1)
    image_storage_key: str = Field(..., min_length=1)
    mask_storage_key: str | None = None
    x: float
    y: float
    rotation: float = 0.0
    scale: float = Field(default=1.0, gt=0.05, le=10.0)
    confidence: float = Field(default=0.8, ge=0.0, le=1.0)
    is_locked: bool = False
    is_verified: bool = False
    placement_source: str = "automatic"
    component_id: str = "C01"
    width: int = Field(default=1, ge=1)
    height: int = Field(default=1, ge=1)
    ocr_orientation_deg: float | None = None


class RenderUnplacedInput(BaseModel):
    """Unplaced fragment retained from Phase 10 solver for completeness reporting."""

    fragment_id: str
    fragment_code: str
    reason: str = "unplaced"


class RenderCanvasSpec(BaseModel):
    """Target canvas bounds and optional configured page dimensions."""

    min_x: float = 0.0
    min_y: float = 0.0
    max_x: float = 1000.0
    max_y: float = 1000.0
    width: float = 1000.0
    height: float = 1000.0
    target_page_width: int | None = None
    target_page_height: int | None = None


class FragmentProvenanceRecord(BaseModel):
    """Exact transform and source checksum lineage for one composited fragment."""

    fragment_id: str
    fragment_code: str
    source_upload_id: str
    source_upload_checksum: str
    image_storage_key: str
    mask_storage_key: str | None = None
    placed_x: float
    placed_y: float
    rotation: float
    scale: float
    affine_matrix_2x3: list[list[float]]
    foreground_pixels: int
    composited_pixels: int
    overlapped_pixels: int
    out_of_bounds_pixels: int
    visible_bbox: list[int]


class OverlapConflictItem(BaseModel):
    """Explicit pair of fragments colliding on rendered canvas pixels."""

    fragment_a_id: str
    fragment_b_id: str
    fragment_a_code: str
    fragment_b_code: str
    overlap_pixels: int
    overlap_ratio: float


class ValidationCheckItem(BaseModel):
    """Individual structured validation rule outcome."""

    check_name: str
    passed: bool
    severity: Literal["info", "warning", "error"]
    count: int = 0
    details: str


class RenderValidationReport(BaseModel):
    """Complete Phase 11 spatial & completeness validation report."""

    is_valid: bool
    has_duplicates: bool
    duplicate_fragment_ids: list[str]
    overlap_pixel_count: int
    overlap_area_ratio: float
    overlap_conflicts: list[OverlapConflictItem]
    out_of_bounds_fragment_ids: list[str]
    out_of_bounds_pixel_count: int
    disconnected_component_count: int
    unplaced_fragment_count: int
    low_confidence_fragment_ids: list[str]
    visible_fragment_pixels: int
    missing_gap_pixels: int
    missing_gap_ratio: float
    checks: list[ValidationCheckItem]


class PixelProvenanceSummary(BaseModel):
    """Per-pixel traceability proof across every non-transparent rendered pixel."""

    total_visible_pixels: int
    traceable_pixels: int
    untraceable_pixels: int
    unique_source_uploads: list[str]
    unique_source_checksums: list[str]
    interpolation: str


class AssemblyStepFrame(BaseModel):
    """Single visual snapshot recorded during cluster locking and FFT-ICP stitching."""

    step_index: int
    stage: str
    title: str
    description: str
    image_storage_key: str = ""
    metrics: dict[str, float] = Field(default_factory=dict)


class OriginalPixelRenderReport(BaseModel):
    """Complete deterministic output metadata, provenance, and validation payload."""

    renderer_version: str = RENDERER_VERSION
    coordinate_convention: str = COORDINATE_CONVENTION
    render_scale: float
    canvas_width: int
    canvas_height: int
    output_sha256: str
    preview_sha256: str
    seamless_sha256: str | None = None
    validation_report: RenderValidationReport
    fragment_provenance: list[FragmentProvenanceRecord]
    pixel_provenance_summary: PixelProvenanceSummary
    assembly_steps: list[AssemblyStepFrame] = Field(default_factory=list)
    processing_ms: float
