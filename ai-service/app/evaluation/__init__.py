"""Phase 14 evaluation suite, synthetic benchmark dataset generator, and version manifest."""

from app.evaluation.dataset_generator import generate_synthetic_sample
from app.evaluation.models import EVALUATION_VERSION, AlgorithmVersionManifest, EvaluationSuiteReport
from app.evaluation.runner import (
    evaluate_sample_end_to_end,
    evaluate_segmentation_sample,
    get_algorithm_manifest,
    run_benchmark_suite,
)

__all__ = [
    "EVALUATION_VERSION",
    "AlgorithmVersionManifest",
    "EvaluationSuiteReport",
    "evaluate_sample_end_to_end",
    "evaluate_segmentation_sample",
    "generate_synthetic_sample",
    "get_algorithm_manifest",
    "run_benchmark_suite",
]
