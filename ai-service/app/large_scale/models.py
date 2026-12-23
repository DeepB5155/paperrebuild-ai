"""Data models for Phase 18 large-scale coarse-to-fine indexing, hierarchical solver, checkpointing & benchmarks."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field

from app.matching.models import FragmentMatchInput, MatchingConfig
from app.reconstruction.models import (
    GlobalSolveResult,
    LockedPlacementAnchor,
    PageDimensionHint,
    PlacedFragmentPose,
    SolverCandidateEdge,
    SolverConfig,
    SolverFragmentNode,
)

PHASE18_VERSION = "1.0.0"

QueuePartition = Literal["interactive", "default", "large_scale"]


class ScaleMatchingConfig(MatchingConfig):
    """Matching configuration extended with deterministic coarse-to-fine prefiltering knobs."""

    enable_coarse_prefilter: bool = True
    coarse_prefilter_min_fragments: int = Field(default=80, ge=10, le=5000)
    coarse_top_peers_per_fragment: int = Field(default=32, ge=4, le=200)
    coarse_max_lab_distance: float = Field(default=68.0, ge=5.0, le=255.0)


class HierarchicalSolveConfig(BaseModel):
    """Controls for staged hierarchical cluster solving and incremental recomputation."""

    cluster_max_size: int = Field(default=48, ge=4, le=250)
    stage1_min_edge_score: float = Field(default=0.58, ge=0.1, le=1.0)
    enable_hierarchical_staging: bool = True
    enable_incremental_reuse: bool = True


class IncrementalDeltaInput(BaseModel):
    """Previously solved poses and changed fragment IDs enabling incremental subgraph recomputation."""

    prior_placements: list[PlacedFragmentPose] = Field(default_factory=list)
    changed_fragment_ids: list[str] = Field(default_factory=list)


class HierarchicalStageReport(BaseModel):
    """Diagnostics for hierarchical clustering, spatial indexing, and incremental reuse."""

    hierarchical_staging_used: bool = False
    stage1_cluster_count: int = 0
    stage2_bridges_used: int = 0
    incremental_reuse_used: bool = False
    reused_fragment_count: int = 0
    recomputed_fragment_count: int = 0
    spatial_index_cell_size_px: float = 0.0
    solve_ms: float = 0.0


class LargeScaleMatchAndSolveRequest(BaseModel):
    """Combined match + hierarchical/incremental solve payload for large fragment sets (up to 2,000+)."""

    fragments: list[FragmentMatchInput] = Field(..., min_length=2)
    nodes: list[SolverFragmentNode] | None = None
    existing_edges: list[SolverCandidateEdge] = Field(default_factory=list)
    locked_anchors: list[LockedPlacementAnchor] = Field(default_factory=list)
    page_hint: PageDimensionHint | None = None
    matching_config: ScaleMatchingConfig = Field(default_factory=ScaleMatchingConfig)
    solver_config: SolverConfig = Field(default_factory=SolverConfig)
    hierarchical_config: HierarchicalSolveConfig = Field(default_factory=HierarchicalSolveConfig)
    incremental_delta: IncrementalDeltaInput | None = None


class LargeScaleSolveResponse(BaseModel):
    """Result combining candidate generation, hierarchical/incremental solve, and resource stats."""

    algorithm_version: str = PHASE18_VERSION
    fragment_count: int
    pairs_considered: int
    pairs_filtered_out: int
    candidates_retained: int
    matching_ms: float
    solve_result: GlobalSolveResult
    hierarchical_report: HierarchicalStageReport
    peak_memory_mb: float = 0.0


class CheckpointShardState(BaseModel):
    """Durable checkpoint payload enabling safe job resumption without candidate loss."""

    job_id: str
    stage: Literal["initializing", "matching_shards", "solving", "completed", "interrupted"]
    total_shards: int
    completed_shards: int
    resumed_count: int = 0
    queue_partition: QueuePartition = "large_scale"
    accumulated_candidates: list[dict[str, Any]] = Field(default_factory=list)
    updated_at_iso: str


class ResumableJobRunReport(BaseModel):
    """Result of executing or resuming a checkpointed multi-shard reconstruction batch job."""

    job_id: str
    status: Literal["completed", "interrupted_checkpoint_saved", "cancelled"]
    resumed_from_checkpoint: bool = False
    resumed_from_shard: int = 0
    total_shards: int
    completed_shards: int
    candidates_produced: int
    pairs_filtered_out: int
    queue_partition: QueuePartition
    elapsed_ms: float
    determinism_sha256: str


class ScaleBenchmarkRow(BaseModel):
    """Measured CPU, memory, throughput, recall, and layout accuracy at a target fragment scale."""

    fragment_count: int
    matching_ms: float
    solve_ms: float
    total_ms: float
    peak_memory_mb: float
    pairs_considered: int
    pairs_filtered_out: int
    candidates_retained: int
    true_neighbor_recall: float
    placed_ratio: float
    kabsch_rmse_px: float
    throughput_frags_per_sec: float


class GpuAccelerationEvaluation(BaseModel):
    """Measured hardware acceleration check (CUDA / DirectML vs CPU vectorized pipeline)."""

    available_onnx_providers: list[str] = Field(default_factory=list)
    cuda_available: bool = False
    cpu_matrix_prefilter_ms_1000: float = 0.0
    gpu_recommended_now: bool = False
    engineering_decision: str


class Phase18StressReport(BaseModel):
    """Complete 200 / 500 / 1,000+ fragment stress test and GPU evaluation report."""

    algorithm_version: str = PHASE18_VERSION
    scales_tested: list[int]
    results: list[ScaleBenchmarkRow] = Field(default_factory=list)
    gpu_evaluation: GpuAccelerationEvaluation
    checkpoint_resumability_verified: bool = True
    incremental_reuse_verified: bool = True
    notes: list[str] = Field(default_factory=list)
    total_benchmark_ms: float = 0.0
