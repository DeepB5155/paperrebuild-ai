"""Phase 18 large-scale coarse-to-fine indexing, hierarchical solving, checkpointing & benchmarks."""

from app.large_scale.checkpointing import (
    PARTITION_QUEUE_NAMES,
    InMemoryCheckpointStore,
    run_or_resume_sharded_matching_job,
    select_queue_partition,
)
from app.large_scale.hierarchical_solver import solve_large_scale_hierarchical
from app.large_scale.indexing import compute_coarse_candidate_peers
from app.large_scale.models import (
    PHASE18_VERSION,
    GpuAccelerationEvaluation,
    HierarchicalSolveConfig,
    HierarchicalStageReport,
    IncrementalDeltaInput,
    LargeScaleMatchAndSolveRequest,
    LargeScaleSolveResponse,
    Phase18StressReport,
    QueuePartition,
    ResumableJobRunReport,
    ScaleBenchmarkRow,
    ScaleMatchingConfig,
)
from app.large_scale.stress_benchmark import (
    benchmark_scale_point,
    build_synthetic_scale_dataset,
    evaluate_hardware_acceleration,
    run_scale_stress_benchmark,
)

__all__ = [
    "PHASE18_VERSION",
    "PARTITION_QUEUE_NAMES",
    "GpuAccelerationEvaluation",
    "HierarchicalSolveConfig",
    "HierarchicalStageReport",
    "InMemoryCheckpointStore",
    "IncrementalDeltaInput",
    "LargeScaleMatchAndSolveRequest",
    "LargeScaleSolveResponse",
    "Phase18StressReport",
    "QueuePartition",
    "ResumableJobRunReport",
    "ScaleBenchmarkRow",
    "ScaleMatchingConfig",
    "benchmark_scale_point",
    "build_synthetic_scale_dataset",
    "compute_coarse_candidate_peers",
    "evaluate_hardware_acceleration",
    "run_or_resume_sharded_matching_job",
    "run_scale_stress_benchmark",
    "select_queue_partition",
    "solve_large_scale_hierarchical",
]
