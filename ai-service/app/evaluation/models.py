"""Versioned schemas for Phase 14 synthetic datasets, accuracy benchmarks, and latency metrics."""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Literal

from pydantic import BaseModel

EVALUATION_VERSION = "1.0.0"

ContentKind = Literal["printed", "handwriting", "table", "diagram", "image", "mixed"]
CutPattern = Literal["straight", "torn", "mixed"]
DegradationKind = Literal["clean", "rotated", "shadowed", "blurred", "missing", "overlapping"]


@dataclass(frozen=True)
class DatasetFragmentTruth:
    """Ground-truth mask, crop, pose, and boundary polygon for one cut fragment."""

    fragment_id: str
    fragment_code: str
    row: int
    col: int
    cut_pattern: CutPattern
    true_x: float
    true_y: float
    true_rotation_deg: float
    applied_crop_rotation_deg: float
    width: int
    height: int
    local_polygon: list[list[float]]
    source_polygon: list[list[float]]
    crop_rgba_png_bytes: bytes
    mask_png_bytes: bytes


@dataclass(frozen=True)
class SyntheticDatasetSample:
    """Labeled benchmark sample with source image, combined scan, ground-truth fragments, and pairs."""

    sample_id: str
    name: str
    cut_pattern: CutPattern
    content_type: ContentKind
    degradation: DegradationKind
    fragment_count_target: int
    rows: int
    cols: int
    page_width: int
    page_height: int
    source_page_png_bytes: bytes
    combined_sheet_png_bytes: bytes
    fragments: list[DatasetFragmentTruth]
    combined_truth_boxes: list[tuple[int, int, int, int]]
    ground_truth_pairs: set[tuple[str, str]]
    dropped_fragment_ids: list[str] = field(default_factory=list)


class SegmentationMetricsReport(BaseModel):
    precision: float
    recall: float
    mean_iou: float
    predicted_count: int
    truth_count: int
    count_accuracy: float
    latency_ms: float
    peak_memory_mb: float


class MatchingMetricsReport(BaseModel):
    precision_at_1: float
    precision_at_k: float
    recall_at_k: float
    false_join_rate: float
    mrr: float
    pairs_considered: int
    pairs_filtered_out: int
    candidates_returned: int
    feature_extraction_ms: float
    matching_ms: float
    throughput_frags_per_sec: float
    peak_memory_mb: float


class ReconstructionMetricsReport(BaseModel):
    placed_count: int
    truth_count: int
    placed_ratio: float
    manual_review_count: int
    manual_correction_effort_ratio: float
    mean_translation_error_px: float
    mean_rotation_error_deg: float
    global_consistency_score: float
    solver_ms: float
    peak_memory_mb: float


class ScenarioBenchmarkResult(BaseModel):
    sample_id: str
    name: str
    fragment_count: int
    cut_pattern: CutPattern
    content_type: ContentKind
    degradation: DegradationKind
    segmentation: SegmentationMetricsReport | None = None
    matching: MatchingMetricsReport
    reconstruction: ReconstructionMetricsReport
    total_pipeline_ms: float
    peak_memory_mb: float


class WorkerQueueMetricsReport(BaseModel):
    jobs_dispatched: int
    jobs_completed: int
    cancelled_skipped: int
    mean_queue_wait_ms: float
    total_wall_ms: float
    throughput_jobs_per_sec: float


class AlgorithmVersionManifest(BaseModel):
    evaluation_version: str
    segmentation_version: str
    feature_version: str
    matching_version: str
    solver_version: str
    rendering_version: str
    enhancement_version: str
    export_version: str


class EvaluationSuiteReport(BaseModel):
    algorithm_versions: AlgorithmVersionManifest
    dataset_split: str
    total_scenarios: int
    scenarios: list[ScenarioBenchmarkResult]
    worker_queue: WorkerQueueMetricsReport | None = None
    summary: dict[str, float]
