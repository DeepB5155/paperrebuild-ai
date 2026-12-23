"""Structured schemas and configuration models for Phase 6 preprocessing."""

from __future__ import annotations

import hashlib
import json
from typing import Literal

from pydantic import BaseModel, Field

PREPROCESSING_VERSION = "1.0.0"


class PreprocessingConfig(BaseModel):
    """Versioned configuration governing deterministic preprocessing and quality thresholds."""

    apply_exif_orientation: bool = True
    apply_perspective_correction: bool = True
    perspective_min_skew_deg: float = 2.5
    normalize_color_space: bool = True
    preview_max_dim: int = Field(default=1600, ge=256, le=4096)
    thumbnail_max_dim: int = Field(default=320, ge=64, le=1024)
    blur_threshold: float = Field(default=80.0, gt=0)
    min_dimension_warning_px: int = Field(default=400, ge=32)
    min_contrast_rms: float = Field(default=28.0, gt=0)
    max_glare_ratio: float = Field(default=0.08, gt=0, le=1.0)
    max_shadow_imbalance: float = Field(default=0.25, gt=0, le=1.0)
    max_perspective_skew_deg: float = Field(default=12.0, gt=0, le=45.0)

    def config_hash(self) -> str:
        """Compute deterministic hash of config parameters and algorithm version."""
        payload = {
            "version": PREPROCESSING_VERSION,
            "config": self.model_dump(mode="json"),
        }
        canonical = json.dumps(payload, sort_keys=True, separators=(",", ":"))
        return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


class CoordinateTransform(BaseModel):
    """Bidirectional projective transform linking working and original image coordinates."""

    original_width: int
    original_height: int
    exif_orientation: int
    oriented_width: int
    oriented_height: int
    working_width: int
    working_height: int
    original_to_working_matrix: list[list[float]]
    working_to_original_matrix: list[list[float]]
    operations: list[str]


class QualityWarning(BaseModel):
    """User-facing quality warning and retake guidance."""

    code: str
    severity: Literal["info", "warning", "critical"]
    metric: str
    value: float
    threshold: float
    message: str
    retake_suggestion: str


class QualityMetrics(BaseModel):
    """Quantitative quality diagnostics calculated on the oriented working image."""

    original_width: int
    original_height: int
    working_width: int
    working_height: int
    channels: int
    color_mode: str
    exif_orientation: int
    blur_laplacian_variance: float
    sharpness_score: float
    mean_brightness: float
    underexposed_ratio: float
    overexposed_ratio: float
    exposure_score: float
    contrast_rms: float
    dynamic_range_p5_p95: float
    contrast_score: float
    glare_ratio: float
    glare_score: float
    shadow_imbalance: float
    shadow_score: float
    background_uniformity: float
    estimated_foreground_ratio: float
    paper_background_contrast: float
    perspective_skew_deg: float
    perspective_distortion_score: float
    perspective_corrected: bool
    quality_score: float
    quality_status: Literal["good", "warning", "poor"]


class QualityReport(BaseModel):
    """Complete Phase 6 quality assessment and provenance metadata."""

    algorithm_version: str = PREPROCESSING_VERSION
    config_hash: str
    source_sha256: str
    metrics: QualityMetrics
    warnings: list[QualityWarning]
    retake_suggestions: list[str]
    coordinate_transform: CoordinateTransform
    processing_ms: float
