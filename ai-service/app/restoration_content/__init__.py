"""Phase 17 advanced restoration, damaged-edge matching, content understanding, and OCR evaluation."""

from app.restoration_content.benchmark import run_phase17_benchmark
from app.restoration_content.content_understanding import (
    analyze_content_intelligence,
    detect_degraded_regions_in_image,
)
from app.restoration_content.edge_matching_damaged import (
    compute_damaged_edge_complement_score,
    evaluate_stain_fold_tolerant_color,
    evaluate_structural_grid_and_diagram_continuity,
)
from app.restoration_content.models import (
    PHASE17_VERSION,
    ContentIntelligenceResult,
    DegradedRegionBox,
    DiagramContinuityAnalysis,
    DocumentTypeSuggestion,
    GeneratedRestorationRegion,
    OcrLanguageEvaluationReport,
    Phase17BenchmarkReport,
    RestorationDerivativeReport,
    RestorationSettings,
    TableStructureAnalysis,
)
from app.restoration_content.ocr_evaluator import evaluate_ocr_language_support
from app.restoration_content.restoration import RestorationBundle, apply_opt_in_restoration

__all__ = [
    "PHASE17_VERSION",
    "ContentIntelligenceResult",
    "DegradedRegionBox",
    "DiagramContinuityAnalysis",
    "DocumentTypeSuggestion",
    "GeneratedRestorationRegion",
    "OcrLanguageEvaluationReport",
    "Phase17BenchmarkReport",
    "RestorationBundle",
    "RestorationDerivativeReport",
    "RestorationSettings",
    "TableStructureAnalysis",
    "analyze_content_intelligence",
    "apply_opt_in_restoration",
    "compute_damaged_edge_complement_score",
    "detect_degraded_regions_in_image",
    "evaluate_ocr_language_support",
    "evaluate_stain_fold_tolerant_color",
    "evaluate_structural_grid_and_diagram_continuity",
    "run_phase17_benchmark",
]
