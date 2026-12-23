"""Data models and explicit output labels for Phase 13 enhancement and export."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field

ENHANCEMENT_VERSION = "1.0.0"
EXPORT_VERSION = "1.0.0"

OUTPUT_LABELS: dict[str, str] = {
    "original": "Original reconstruction",
    "enhanced": "Enhanced derivative",
    "ai_fill": "AI-generated fill derivative",
}


class EnhancementSettings(BaseModel):
    """Configurable conventional cleanup parameters + strict opt-in AI fill toggle."""

    lighting_normalization: bool = True
    background_cleanup: bool = True
    denoise_strength: float = Field(default=0.35, ge=0.0, le=1.0)
    contrast_gain: float = Field(default=1.15, ge=0.5, le=2.0)
    color_normalization: bool = True
    sharpen_amount: float = Field(default=0.25, ge=0.0, le=1.0)
    enable_ai_fill: bool = False
    restore_ruled_lines: bool = True
    restore_paper_grain: bool = True
    clean_output: bool = False
    ai_fill_label_text: str = "AI-GENERATED FILL - NOT ORIGINAL PIXELS"


class GeneratedRegionBox(BaseModel):
    """Explicit bounding box of pixels synthesized by opt-in AI fill."""

    x: int
    y: int
    width: int
    height: int
    pixel_count: int


class FragmentOverlayBox(BaseModel):
    """Optional fragment bounding box metadata used for export diagnostic overlays."""

    fragment_code: str
    x: int
    y: int
    width: int
    height: int
    confidence: float = 1.0
    is_locked: bool = False


class EnhancementReport(BaseModel):
    """Full provenance and metadata report for an enhanced and/or AI-fill derivative."""

    enhancement_version: str = ENHANCEMENT_VERSION
    output_label: str = OUTPUT_LABELS["enhanced"]
    source_version_id: str
    source_original_sha256: str
    enhanced_sha256: str
    ai_fill_enabled: bool = False
    ai_fill_output_label: str | None = None
    ai_fill_sha256: str | None = None
    generated_regions: list[GeneratedRegionBox] = Field(default_factory=list)
    generated_pixel_count: int = 0
    generated_area_ratio: float = 0.0
    ruled_lines_restored_count: int = 0
    settings: EnhancementSettings
    processing_ms: float


class ExportPageInput(BaseModel):
    """Single immutable page version image to include in an export package."""

    page_id: str
    page_number: int = Field(ge=1)
    version_id: str
    version_number: int = Field(ge=1)
    image_storage_key: str
    output_type: Literal["original", "enhanced", "ai_fill"] = "original"
    fragment_boxes: list[FragmentOverlayBox] = Field(default_factory=list)


class ExportSettings(BaseModel):
    """Export format, page sizing, resolution, JPEG quality, and optional diagnostic overlays."""

    format: Literal["png", "jpg", "pdf"] = "png"
    output_type: Literal["original", "enhanced", "ai_fill"] = "original"
    page_size: Literal["original", "a4", "letter"] = "original"
    dpi: int = Field(default=150, ge=72, le=600)
    jpg_quality: int = Field(default=92, ge=50, le=100)
    jpg_background_rgb: list[int] = Field(default_factory=lambda: [255, 255, 255])
    include_boundaries: bool = False
    include_confidence: bool = False
    include_gaps: bool = False


class ExportPageProvenance(BaseModel):
    """Recorded source version and pixel digest for one exported page."""

    page_id: str
    page_number: int
    version_id: str
    version_number: int
    output_label: str
    source_image_sha256: str
    rendered_width: int
    rendered_height: int


class ExportPackageResult(BaseModel):
    """Complete export artifact metadata and source lineage."""

    export_version: str = EXPORT_VERSION
    format: Literal["png", "jpg", "pdf"]
    output_type: Literal["original", "enhanced", "ai_fill"]
    output_label: str
    output_storage_key: str
    file_name: str
    content_type: str
    file_size_bytes: int
    file_sha256: str
    page_count: int
    pages: list[ExportPageProvenance]
    settings: ExportSettings
    processing_ms: float
