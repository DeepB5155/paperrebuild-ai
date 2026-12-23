"""Schemas for Phase 17 damaged-edge matching, content understanding, OCR eval, and opt-in restoration."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field

PHASE17_VERSION = "1.0.0"

DocumentTypeKind = Literal[
    "printed_text",
    "tabular_ledger",
    "technical_diagram",
    "handwritten_notes",
    "photographic_scan",
    "mixed_document",
    "unknown",
]


class DocumentTypeSuggestion(BaseModel):
    """Advisory document-type classification; never a hard dependency for reconstruction."""

    suggested_type: DocumentTypeKind = "unknown"
    confidence: float = Field(default=0.0, ge=0.0, le=1.0)
    is_advisory_only: bool = True
    hard_dependency: bool = False
    scores_by_type: dict[str, float] = Field(default_factory=dict)
    clues: list[str] = Field(default_factory=list)


class ContinuityVector(BaseModel):
    """Detected border-approaching structural line or stroke ready for cross-seam continuation."""

    orientation: Literal["horizontal", "vertical", "diagonal"]
    anchor_x: float
    anchor_y: float
    angle_deg: float
    length_px: float
    near_boundary: bool = True


class TableStructureAnalysis(BaseModel):
    """Row/column grid structure and cross-seam line continuity summary."""

    has_table_structure: bool = False
    horizontal_lines: int = 0
    vertical_lines: int = 0
    estimated_rows: int = 0
    estimated_cols: int = 0
    grid_regularity_score: float = Field(default=0.0, ge=0.0, le=1.0)
    continuity_vectors: list[ContinuityVector] = Field(default_factory=list)


class DiagramContinuityAnalysis(BaseModel):
    """Diagram/chart stroke density and border-crossing orientation continuity analysis."""

    has_diagram_structure: bool = False
    stroke_density: float = Field(default=0.0, ge=0.0, le=1.0)
    dominant_stroke_orientations_deg: list[float] = Field(default_factory=list)
    border_exit_strokes: int = 0
    continuity_readiness_score: float = Field(default=0.0, ge=0.0, le=1.0)


DegradationRegionKind = Literal[
    "fold_crease",
    "stain_discoloration",
    "faded_low_contrast",
    "torn_damaged_edge",
]


class DegradedRegionBox(BaseModel):
    """Uncertain or degraded image region surfaced for human review or opt-in restoration."""

    region_id: str
    fragment_id: str | None = None
    fragment_code: str | None = None
    kind: DegradationRegionKind
    x: int
    y: int
    width: int
    height: int
    severity: float = Field(ge=0.0, le=1.0)
    confidence: float = Field(ge=0.0, le=1.0)
    requires_review: bool = True
    summary: str


class ContentIntelligenceResult(BaseModel):
    """Combined Phase 17 content understanding, table/diagram continuity, and degraded region review."""

    algorithm_version: str = PHASE17_VERSION
    document_type_suggestion: DocumentTypeSuggestion
    table_structure: TableStructureAnalysis
    diagram_continuity: DiagramContinuityAnalysis
    degraded_regions: list[DegradedRegionBox] = Field(default_factory=list)
    review_recommended: bool = False
    ocr_script_summary: dict[str, int] = Field(default_factory=dict)
    processing_ms: float = 0.0


class OcrScriptEvaluationRow(BaseModel):
    """Measured OCR evaluation summary for a language script or handwriting category."""

    script_id: str
    label: str
    model_support_status: Literal[
        "supported_measured",
        "partial_latin_fallback",
        "unsupported_requires_specialized_model",
    ]
    engine_backend: str
    samples_tested: int = 0
    detection_rate: float = Field(default=0.0, ge=0.0, le=1.0)
    char_accuracy: float = Field(default=0.0, ge=0.0, le=1.0)
    mean_confidence: float = Field(default=0.0, ge=0.0, le=1.0)
    latency_ms: float = 0.0
    notes: str = ""


class OcrLanguageEvaluationReport(BaseModel):
    """Measured multilingual OCR and handwriting support assessment."""

    algorithm_version: str = PHASE17_VERSION
    active_backend: str
    evaluated_scripts: list[OcrScriptEvaluationRow] = Field(default_factory=list)
    summary_notes: list[str] = Field(default_factory=list)
    processing_ms: float = 0.0


class RestorationSettings(BaseModel):
    """Explicit opt-in parameters for separately labeled restorative derivative generation."""

    enable_restoration: bool = False
    explicit_user_consent: bool = False
    restore_missing_gaps: bool = True
    normalize_stains: bool = True
    smooth_fold_creases: bool = True
    recover_faded_text: bool = True
    target_region_ids: list[str] | None = None
    restoration_label_text: str = "RESTORED DERIVATIVE - GENERATED REGIONS ANNOTATED"


class GeneratedRestorationRegion(BaseModel):
    """Explicitly annotated generated/modified pixel region produced by opt-in restoration."""

    region_id: str
    kind: Literal[
        "missing_gap_fill",
        "stain_normalization",
        "crease_smoothing",
        "contrast_recovery",
    ]
    x: int
    y: int
    width: int
    height: int
    pixel_count: int
    confidence: float = Field(ge=0.0, le=1.0)
    annotation_label: str


class RestorationDerivativeReport(BaseModel):
    """Provenance and region annotations proving authoritative original remains unmodified."""

    algorithm_version: str = PHASE17_VERSION
    output_label: str = "Restored derivative (opt-in)"
    source_version_id: str
    source_original_sha256: str
    restored_sha256: str
    mask_sha256: str
    explicit_consent_recorded: bool = True
    preserved_original_unmodified: bool = True
    generated_regions: list[GeneratedRestorationRegion] = Field(default_factory=list)
    generated_pixel_count: int = 0
    generated_area_ratio: float = 0.0
    settings: RestorationSettings
    processing_ms: float = 0.0


class DamagedEdgeBenchmarkScenario(BaseModel):
    """Measured comparison of baseline vs Phase 17 damaged/complex-content matching."""

    scenario_id: str
    degradation_kind: str
    baseline_true_pair_score: float
    phase17_true_pair_score: float
    score_lift: float
    baseline_top1_correct: bool
    phase17_top1_correct: bool
    evidence_notes: list[str] = Field(default_factory=list)


class Phase17BenchmarkReport(BaseModel):
    """Aggregate benchmark report comparing Phase 17 against Phase 14 baseline matching."""

    algorithm_version: str = PHASE17_VERSION
    scenarios_tested: int
    baseline_top1_accuracy: float
    phase17_top1_accuracy: float
    mean_score_lift: float
    scenarios: list[DamagedEdgeBenchmarkScenario] = Field(default_factory=list)
    ocr_evaluation: OcrLanguageEvaluationReport
    processing_ms: float = 0.0
