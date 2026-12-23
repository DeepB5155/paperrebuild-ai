"""Versioned schemas for Phase 16 multi-page fragment clustering, ordering, and front/back analysis."""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field

MULTIPAGE_VERSION = "1.0.0"


class OcrTextLineHint(BaseModel):
    """Lightweight OCR line hint with normalized vertical position for header/footer detection."""

    text: str
    confidence: float = Field(default=0.8, ge=0.0, le=1.0)
    y_ratio: float = Field(default=0.5, ge=0.0, le=1.0)


class MultiPageFragmentInput(BaseModel):
    """Per-fragment descriptors extracted in Phase 7-8 used for multi-page clustering and ordering."""

    fragment_id: str
    fragment_code: str
    current_page_id: str | None = None
    current_page_number: int | None = None
    width: int = Field(ge=1)
    height: int = Field(ge=1)
    area_px: float = Field(default=1000.0, ge=1.0)
    lab_mean: list[float] = Field(default_factory=lambda: [230.0, 128.0, 128.0])
    rgb_histogram_24: list[float] = Field(default_factory=list)
    texture_histogram_8: list[float] = Field(default_factory=list)
    dominant_orientation_deg: float = 0.0
    ink_coverage_ratio: float = Field(default=0.05, ge=0.0, le=1.0)
    horizontal_line_count: int = 0
    vertical_line_count: int = 0
    diagram_stroke_density: float = 0.0
    ocr_text: str = ""
    ocr_lines: list[OcrTextLineHint] = Field(default_factory=list)


class MultiPageConfig(BaseModel):
    """Configurable thresholds preserving uncertain fragments unassigned rather than forced."""

    min_assignment_confidence: float = Field(default=0.58, ge=0.1, le=0.95)
    min_cluster_similarity: float = Field(default=0.52, ge=0.1, le=0.95)
    target_page_count: int | None = Field(default=None, ge=1, le=200)
    allow_front_back_detection: bool = True
    single_page_mode: bool = False


class AssignmentClue(BaseModel):
    """Explainable evidence contributing to page clustering, sequence, or front/back linking."""

    kind: Literal[
        "paper_color",
        "visual_style",
        "dimensions",
        "typography",
        "content_continuity",
        "header_footer_template",
        "page_number_ref",
        "front_back_clue",
    ]
    weight: float = Field(ge=0.0, le=1.0)
    summary: str


class FragmentPageAssignment(BaseModel):
    """Cluster assignment result for one fragment (kept unassigned when evidence is weak)."""

    fragment_id: str
    fragment_code: str
    suggested_cluster_id: str | None = None
    suggested_page_index: int | None = None
    status: Literal["assigned", "unassigned_uncertain"]
    confidence: float = Field(ge=0.0, le=1.0)
    runner_up_cluster_id: str | None = None
    runner_up_confidence: float | None = None
    clues: list[AssignmentClue] = Field(default_factory=list)
    uncertainty_reason: str | None = None


class DetectedHeaderFooterPattern(BaseModel):
    """Repeated header, footer, or template signature shared across fragments/clusters."""

    role: Literal["header", "footer", "template"]
    normalized_text: str
    occurrence_count: int
    cluster_ids: list[str]
    fragment_ids: list[str]
    layout_signature: str


class FrontBackLinkSuggestion(BaseModel):
    """Potential recto/verso (front/back) page relationship supported by evidence."""

    cluster_a_id: str
    cluster_b_id: str
    suggested_front_cluster_id: str
    suggested_back_cluster_id: str
    confidence: float = Field(ge=0.0, le=1.0)
    evidence: list[str]


class SuggestedPageCluster(BaseModel):
    """Ordered cluster representing a candidate reconstructed page with explainable clues."""

    cluster_id: str
    suggested_order: int
    page_number_hint: int | None = None
    extracted_header: str | None = None
    extracted_footer: str | None = None
    template_signature: str
    fragment_ids: list[str]
    mean_confidence: float = Field(ge=0.0, le=1.0)
    ordering_confidence: float = Field(ge=0.0, le=1.0)
    ordering_clues: list[str] = Field(default_factory=list)


class MultiPageDiagnostics(BaseModel):
    """Aggregate summary of multi-page clustering confidence and non-forced uncertainty behavior."""

    total_fragments: int
    assigned_count: int
    unassigned_count: int
    cluster_count: int
    front_back_pairs_found: int
    repeated_patterns_found: int
    single_page_preserved: bool
    notes: list[str] = Field(default_factory=list)


class MultiPageIntelligenceResult(BaseModel):
    """Complete Phase 16 multi-page clustering, ordering, and front/back response payload."""

    algorithm_version: str = MULTIPAGE_VERSION
    clusters: list[SuggestedPageCluster]
    assignments: list[FragmentPageAssignment]
    unassigned_fragments: list[FragmentPageAssignment]
    detected_patterns: list[DetectedHeaderFooterPattern]
    front_back_links: list[FrontBackLinkSuggestion]
    diagnostics: MultiPageDiagnostics
    processing_ms: float
