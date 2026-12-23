"""Typed data models for Phase 7 segmentation, contours, masks, and transforms."""

from __future__ import annotations

from dataclasses import dataclass
from typing import Literal

from pydantic import BaseModel, Field

SEGMENTATION_VERSION = "1.0.0"


class SegmentationConfig(BaseModel):
    """Configuration parameters for Phase 7 fragment segmentation."""

    upload_type: Literal["individual", "combined"] = "individual"
    segmentation_mode: Literal["automatic", "individual", "combined"] = "automatic"
    remove_background: bool = True
    detect_overlapping_pieces: bool = True
    minimum_fragment_area: int = Field(default=500, ge=64, le=10_000_000)
    padding_px: int = Field(default=8, ge=0, le=64)


class BoundingBox(BaseModel):
    """Axis-aligned bounding box in working-image pixel coordinates."""

    x: int
    y: int
    width: int
    height: int


class SegmentedFragmentMetadata(BaseModel):
    """Metadata produced for a detected, edited, split, or merged fragment."""

    index: int
    bounding_box: BoundingBox
    source_polygon: list[list[float]]
    local_polygon: list[list[float]]
    source_to_fragment_matrix: list[list[float]]
    fragment_to_source_matrix: list[list[float]]
    crop_width: int
    crop_height: int
    area_px: float
    perimeter_px: float
    edge_type: Literal["straight", "irregular", "mixed", "unknown"]
    rotation_hint: float
    quality_score: float
    is_touching_split: bool = False
    is_overlapping_suspect: bool = False


@dataclass(frozen=True)
class SegmentedFragmentData:
    """Extracted fragment raster assets paired with structured geometry metadata."""

    metadata: SegmentedFragmentMetadata
    crop_rgba_png_bytes: bytes
    mask_png_bytes: bytes


@dataclass(frozen=True)
class SegmentationOutput:
    """Full segmentation run output including annotated overlay preview and fragments."""

    algorithm_version: str
    working_width: int
    working_height: int
    background_type: str
    overlay_png_bytes: bytes
    fragments: list[SegmentedFragmentData]
    processing_ms: float
