"""Versioned schemas for Phase 8 fragment geometry, edge, visual, and OCR features."""

from __future__ import annotations

from dataclasses import dataclass
from typing import Literal

from pydantic import BaseModel

FEATURE_VERSION = "1.0.0"


class GeometryFeatures(BaseModel):
    """Mask-derived geometric properties in fragment-local coordinates."""

    area_px: float
    perimeter_px: float
    width: int
    height: int
    aspect_ratio: float
    centroid: list[float]
    bounding_box: list[int]
    convex_hull_area: float
    solidity: float
    principal_orientation_deg: float
    corner_count: int
    corners: list[list[float]]
    contour_points_count: int
    curvature_mean: float
    curvature_std: float
    approx_straight_segments_count: int


class BoundaryEdgeSegment(BaseModel):
    """Descriptor for one boundary edge segment between contour corners."""

    segment_index: int
    start_point: list[float]
    end_point: list[float]
    length_px: float
    tangent_deg: float
    curvature_mean: float
    curvature_std: float
    roughness: float
    edge_class: Literal["straight", "irregular", "mixed"]
    edge_confidence: float
    shape_signature: list[float]
    near_edge_mean_rgb: list[float]
    near_edge_gradient_energy: float


class EdgeFeatures(BaseModel):
    """Aggregate and per-segment contour boundary descriptors."""

    overall_edge_class: Literal["straight", "irregular", "mixed", "unknown"]
    straight_edge_ratio: float
    irregular_edge_ratio: float
    dominant_sides_count: int
    segments: list[BoundaryEdgeSegment]


class LineAnchor(BaseModel):
    """Stroke/table/baseline line endpoint approaching a fragment boundary."""

    orientation: Literal["horizontal", "vertical"]
    x1: float
    y1: float
    x2: float
    y2: float
    length_px: float


class VisualFeatures(BaseModel):
    """Masked appearance, texture, keypoint, table, and diagram descriptors."""

    rgb_histogram_24: list[float]
    lab_mean: list[float]
    lab_std: list[float]
    dominant_colors_rgb: list[list[int]]
    gradient_orientation_hist_8: list[float]
    texture_histogram_8: list[float]
    texture_contrast: float
    texture_entropy: float
    keypoint_count: int
    keypoint_spatial_quadrants: list[float]
    table_line_count: int
    horizontal_line_count: int
    vertical_line_count: int
    diagram_stroke_density: float
    ink_coverage_ratio: float
    photographic_region_ratio: float
    line_continuity_anchors: list[LineAnchor]
    content_type_hints: list[str]


class OcrTextBox(BaseModel):
    """Single OCR detection inside a fragment."""

    text: str
    confidence: float
    box_polygon: list[list[float]]
    center: list[float]
    angle_deg: float
    orientation_bucket: int


class OcrResult(BaseModel):
    """OCR evidence payload paired with explicit reliability limits and failure reasons."""

    ocr_available: bool
    engine_backend: str
    script: str
    recognized_text: str
    mean_confidence: float
    box_count: int
    dominant_orientation_deg: float
    boxes: list[OcrTextBox]
    status: Literal["completed", "no_text_detected", "skipped_low_resolution", "disabled", "unavailable", "failed"]
    limitations: str
    failure_reason: str | None = None


class FeatureQualityIndicators(BaseModel):
    """Explicit indicators of signal completeness and mask isolation."""

    feature_quality_score: float
    missing_signals: list[str]
    mask_coverage_ratio: float
    background_leak_prevented: bool
    is_low_resolution_for_ocr: bool


class FragmentFeatureReport(BaseModel):
    """Complete deterministic Phase 8 output for one fragment."""

    fragment_id: str
    fragment_code: str
    feature_version: str = FEATURE_VERSION
    feature_hash: str
    geometry: GeometryFeatures
    edges: EdgeFeatures
    visual: VisualFeatures
    ocr: OcrResult
    quality_indicators: FeatureQualityIndicators
    processing_ms: float


@dataclass(frozen=True)
class FeatureExtractionOutput:
    """In-memory feature report paired with debug visualization PNG bytes."""

    report: FragmentFeatureReport
    debug_overlay_png_bytes: bytes
