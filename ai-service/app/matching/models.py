"""Data models for Phase 9 pairwise candidate filtering, scoring, and transforms."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field

from app.feature_extraction.models import EdgeFeatures, GeometryFeatures, OcrResult, VisualFeatures

MATCHING_VERSION = "1.0.0"


class MatchingWeights(BaseModel):
    """Configurable experimental signal weights normalized over available signals."""

    geometry: float = Field(default=0.30, ge=0.0, le=1.0)
    edge: float = Field(default=0.25, ge=0.0, le=1.0)
    visual: float = Field(default=0.20, ge=0.0, le=1.0)
    ocr: float = Field(default=0.15, ge=0.0, le=1.0)
    color: float = Field(default=0.10, ge=0.0, le=1.0)
    is_experimental: bool = True


class MatchingConfig(BaseModel):
    """Parameters governing candidate filtering, pairwise scoring, and top-K pruning."""

    top_k_per_fragment: int = Field(default=5, ge=1, le=50)
    max_candidates_total: int = Field(default=500, ge=10, le=25000)
    min_edge_length_ratio: float = Field(default=0.55, ge=0.1, le=1.0)
    min_edge_length_px: float = Field(default=12.0, ge=4.0, le=1000.0)
    min_score_threshold: float = Field(default=0.20, ge=0.0, le=1.0)
    max_polygon_overlap_ratio: float = Field(default=0.15, ge=0.0, le=1.0)
    max_edge_pairs_per_fragment_pair: int = Field(default=8, ge=1, le=64)
    allow_rotation: bool = True
    weights: MatchingWeights = Field(default_factory=MatchingWeights)


class FragmentMatchInput(BaseModel):
    """Extracted fragment descriptors and polygon needed for pairwise matching."""

    fragment_id: str
    fragment_code: str
    edge_type: str = "unknown"
    boundary_polygon: list[list[float]] = Field(default_factory=list)
    geometry: GeometryFeatures
    edges: EdgeFeatures
    visual: VisualFeatures
    ocr: OcrResult | None = None


class PairwiseTransformEstimate(BaseModel):
    """Relative rigid transform aligning Fragment B onto Fragment A along a candidate seam."""

    edge_a_index: int
    edge_b_index: int
    relative_rotation_deg: float
    translation_xy: list[float]
    scale: float = 1.0
    anchor_a_xy: list[float]
    anchor_b_xy: list[float]
    seam_length_px: float
    overlap_penalty_ratio: float


class ScoreBreakdown(BaseModel):
    """Transparent component scores, signal availability, and explanation evidence."""

    geometry_score: float | None = None
    edge_score: float | None = None
    visual_score: float | None = None
    ocr_score: float | None = None
    color_score: float | None = None
    available_signals: list[str]
    unavailable_signals: list[str]
    weights_used: dict[str, float]
    weights_experimental_note: str
    normalized_total: float
    confidence_tier: Literal["high", "medium", "uncertain"]
    evidence_notes: list[str]


class CandidateMatchOutput(BaseModel):
    """Ranked candidate pair with pairwise transform and score breakdown."""

    fragment_a_id: str
    fragment_b_id: str
    fragment_a_code: str
    fragment_b_code: str
    rank_for_a: int
    edge_a_class: str
    edge_b_class: str
    score: float
    score_breakdown: ScoreBreakdown
    transform: PairwiseTransformEstimate


class MatchingRunResult(BaseModel):
    """Top-K pairwise matching summary for a page of fragments."""

    algorithm_version: str = MATCHING_VERSION
    fragment_count: int
    pairs_considered: int
    pairs_filtered_out: int
    candidates: list[CandidateMatchOutput]
    processing_ms: float
