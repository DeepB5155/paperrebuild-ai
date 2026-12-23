"""Data models for Phase 10 global reconstruction graph, solver, and diagnostics."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field

SOLVER_VERSION = "2.0.0"


class SolverConfig(BaseModel):
    """Tunable parameters for deterministic global layout reconstruction."""

    min_anchor_score: float = Field(default=0.50, ge=0.0, le=1.0)
    min_edge_score: float = Field(default=0.25, ge=0.0, le=1.0)
    max_pair_overlap_ratio: float = Field(default=0.14, ge=0.0, le=1.0)
    max_cycle_translation_error_px: float = Field(default=28.0, ge=1.0, le=500.0)
    max_cycle_rotation_error_deg: float = Field(default=10.0, ge=0.5, le=90.0)
    max_placement_overlap_ratio: float = Field(default=0.12, ge=0.0, le=1.0)
    refine_iterations: int = Field(default=12, ge=0, le=100)
    allow_partial: bool = True
    max_alternative_layouts: int = Field(default=3, ge=1, le=5)
    component_gap_px: float = Field(default=48.0, ge=8.0, le=400.0)
    canvas_margin_px: float = Field(default=24.0, ge=0.0, le=200.0)
    defer_ambiguous_outer_bridges: bool = False
    strategy: Literal["auto", "greedy", "beam_dsu"] = "auto"
    beam_width: int = Field(default=0, ge=0, le=16)
    enable_local_repair: bool = True
    max_solve_time_ms: int = Field(default=3000, ge=250, le=30000)


class SolverFragmentNode(BaseModel):
    """Minimal fragment geometry descriptor required for global layout solving."""

    fragment_id: str
    fragment_code: str
    width: int = Field(ge=1)
    height: int = Field(ge=1)
    area_px: float = Field(ge=1.0)
    boundary_polygon: list[list[float]] = Field(default_factory=list)
    is_verified: bool = False


class SolverCandidateEdge(BaseModel):
    """Pairwise relationship edge from Phase 9 matching or human review."""

    match_id: str
    fragment_a_id: str
    fragment_b_id: str
    score: float = Field(ge=0.0, le=1.0)
    status: Literal["proposed", "accepted", "rejected", "reviewed"] = "proposed"
    confidence_tier: Literal["high", "medium", "uncertain"] = "medium"
    relative_rotation_deg: float
    translation_xy: list[float]
    anchor_a_xy: list[float]
    anchor_b_xy: list[float]
    seam_length_px: float = Field(default=0.0, ge=0.0)
    overlap_penalty_ratio: float = Field(default=0.0, ge=0.0, le=1.0)
    is_ambiguous_outer: bool = False


class LockedPlacementAnchor(BaseModel):
    """Manually locked or user-pinned placement constraint respected by the solver."""

    fragment_id: str
    x: float
    y: float
    rotation: float = 0.0
    scale: float = Field(default=1.0, gt=0.1, le=10.0)
    is_verified: bool = True


class PageDimensionHint(BaseModel):
    """Optional page configuration used for bounds checking and partial packing."""

    page_size: str | None = None
    width: int | None = None
    height: int | None = None


class PlacedFragmentPose(BaseModel):
    """Resolved rigid pose of one fragment on the global page canvas."""

    fragment_id: str
    fragment_code: str
    x: float
    y: float
    rotation: float
    scale: float = 1.0
    confidence: float
    is_locked: bool = False
    is_verified: bool = False
    placement_source: Literal["automatic", "manual"] = "automatic"
    component_id: str
    needs_review: bool = False
    review_reasons: list[str] = Field(default_factory=list)


class UnplacedFragmentInfo(BaseModel):
    """Fragment intentionally left unplaced due to missing, weak, or contradictory evidence."""

    fragment_id: str
    fragment_code: str
    reason: str
    best_candidate_score: float | None = None
    candidate_match_ids: list[str] = Field(default_factory=list)


class ContradictionRecord(BaseModel):
    """Explicit cycle closure, physical overlap, or anchor conflict detected during solving."""

    kind: Literal["cycle_closure_mismatch", "overlap_conflict", "locked_anchor_conflict", "duplicate_edge"]
    severity: Literal["warning", "error"] = "warning"
    fragment_ids: list[str]
    match_ids: list[str]
    translation_error_px: float | None = None
    rotation_error_deg: float | None = None
    overlap_ratio: float | None = None
    resolution_action: str
    details: str


class ConnectedComponentGroup(BaseModel):
    """Coherent partial group of fragments connected by consistent joins."""

    component_id: str
    fragment_ids: list[str]
    edge_match_ids: list[str]
    mean_confidence: float
    bounding_box: list[float]


class CanvasBounds(BaseModel):
    """Inferred canvas dimensions derived from placed polygons and page settings."""

    min_x: float
    min_y: float
    max_x: float
    max_y: float
    width: float
    height: float
    inferred_from_page_settings: bool = False
    target_page_width: int | None = None
    target_page_height: int | None = None
    exceeds_page_bounds: bool = False


class AlternativeLayoutSummary(BaseModel):
    """Distinct plausible layout branch generated when competing joins/conflicts exist."""

    layout_index: int
    placed_count: int
    unplaced_count: int
    global_score: float
    semantic_compactness_score: float = 0.0
    global_energy_score: float = 0.0
    contradiction_count: int
    reason: str
    placements: list[PlacedFragmentPose]
    unplaced_fragments: list[UnplacedFragmentInfo]
    canvas_bounds: CanvasBounds


class SolverDiagnostics(BaseModel):
    """Transparent summary of graph coverage, consistency, residuals, and review needs."""

    nodes_total: int
    edges_total: int
    accepted_edges_used: int
    rejected_edges_ignored: int
    placed_count: int
    unplaced_count: int
    component_count: int
    cycle_contradictions: int
    overlap_conflicts: int
    locked_anchor_count: int
    global_consistency_score: float
    mean_seam_residual_px: float
    requires_manual_review: bool
    strategy_used: str = "greedy"
    notes: list[str] = Field(default_factory=list)


class GlobalSolveResult(BaseModel):
    """Complete deterministic Phase 10 layout proposal and audit payload."""

    algorithm_version: str = SOLVER_VERSION
    best_layout_index: int = 0
    placements: list[PlacedFragmentPose]
    unplaced_fragments: list[UnplacedFragmentInfo]
    components: list[ConnectedComponentGroup]
    contradictions: list[ContradictionRecord]
    alternatives: list[AlternativeLayoutSummary]
    canvas_bounds: CanvasBounds
    diagnostics: SolverDiagnostics
    processing_ms: float
