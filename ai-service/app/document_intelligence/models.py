"""Schemas for Phase 19 document intelligence, searchable OCR layer, table extraction, PDF & Q&A."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field

PHASE19_VERSION = "1.0.0"


class PositionedFragmentOcrInput(BaseModel):
    """Fragment placement pose paired with OCR detections and structural line anchors."""

    fragment_id: str
    fragment_code: str
    pose_x: float = 0.0
    pose_y: float = 0.0
    pose_rotation_deg: float = 0.0
    pose_scale: float = 1.0
    width: int = 0
    height: int = 0
    ocr_text: str = ""
    ocr_boxes: list[dict[str, Any]] = Field(default_factory=list)
    line_anchors: list[dict[str, Any]] = Field(default_factory=list)
    horizontal_line_count: int = 0
    vertical_line_count: int = 0
    diagram_stroke_density: float = 0.0


class PageOcrTextRegion(BaseModel):
    """Searchable OCR text region mapped onto authoritative reconstructed page coordinates."""

    region_id: str
    fragment_id: str
    fragment_code: str
    page_id: str
    page_number: int
    ocr_text: str
    display_text: str
    confidence: float = Field(ge=0.0, le=1.0)
    page_x: float
    page_y: float
    page_width: float
    page_height: float
    is_user_corrected: bool = False
    correction_note: str | None = None
    source_layer: Literal["ocr_transcription_derived"] = "ocr_transcription_derived"
    original_pixels_preserved: bool = True


class ExtractedTableCell(BaseModel):
    """Single cell inside a structured extracted table linked to fragment/page coordinates."""

    row_index: int
    col_index: int
    text: str
    confidence: float = Field(ge=0.0, le=1.0)
    page_x: float
    page_y: float
    page_width: float
    page_height: float
    source_fragment_id: str
    source_fragment_code: str


class ExtractedTableRecord(BaseModel):
    """Structured table extracted from reconstructed page regions with cell provenance."""

    table_id: str
    page_id: str
    page_number: int
    row_count: int
    col_count: int
    confidence: float = Field(ge=0.0, le=1.0)
    page_x: float
    page_y: float
    page_width: float
    page_height: float
    cells: list[ExtractedTableCell] = Field(default_factory=list)
    csv_preview: str = ""
    provenance_fragment_ids: list[str] = Field(default_factory=list)


class DocumentCategorizationSuggestion(BaseModel):
    """Advisory document category inferred from indexed OCR/corrected text and layout clues."""

    category: Literal[
        "invoice_financial",
        "contract_legal",
        "technical_report",
        "correspondence_memo",
        "ledger_table",
        "diagram_schematic",
        "archival_general",
    ] = "archival_general"
    confidence: float = Field(default=0.0, ge=0.0, le=1.0)
    is_advisory_only: bool = True
    keywords_matched: list[str] = Field(default_factory=list)
    explanation: str = ""


class PageDocumentIntelligencePayload(BaseModel):
    """Extracted searchable text layer, structured tables, and category suggestion for one page."""

    algorithm_version: str = PHASE19_VERSION
    page_id: str
    page_number: int
    text_regions: list[PageOcrTextRegion] = Field(default_factory=list)
    extracted_tables: list[ExtractedTableRecord] = Field(default_factory=list)
    categorization: DocumentCategorizationSuggestion
    full_page_text: str = ""
    original_pixels_note: str = (
        "Extracted text and tables are derived searchable layers; authoritative reconstructed image pixels are unchanged."
    )
    processing_ms: float = 0.0


class SearchHitItem(BaseModel):
    """Exact page & region search match inside a single project."""

    hit_id: str
    project_id: str
    page_id: str
    page_number: int
    region_id: str
    fragment_id: str
    fragment_code: str
    snippet: str
    matched_text: str
    is_user_corrected: bool = False
    source_layer: str = "ocr_transcription_derived"
    page_x: float
    page_y: float
    page_width: float
    page_height: float
    score: float


class ProjectSearchResult(BaseModel):
    """Project-scoped full-text search results ordered by relevance."""

    algorithm_version: str = PHASE19_VERSION
    project_id: str
    query: str
    total_hits: int
    hits: list[SearchHitItem] = Field(default_factory=list)
    processing_ms: float = 0.0


class GroundedCitation(BaseModel):
    """Source page, fragment, and region bounding citation backing every Q&A / summary statement."""

    citation_id: str
    page_id: str
    page_number: int
    region_id: str
    fragment_id: str
    fragment_code: str
    quoted_text: str
    page_x: float
    page_y: float
    page_width: float
    page_height: float
    confidence: float
    is_user_corrected: bool = False


class DocumentQaResult(BaseModel):
    """Grounded summary or extractive answer strictly citing source pages and coordinates."""

    algorithm_version: str = PHASE19_VERSION
    project_id: str
    question: str
    answer: str
    summary_lines: list[str] = Field(default_factory=list)
    grounded: bool = True
    no_ungrounded_generation: bool = True
    ocr_vs_pixel_disclaimer: str = (
        "Answer is grounded strictly in indexed OCR/user-corrected transcriptions paired with source page coordinates; original image pixels were not modified."
    )
    citations: list[GroundedCitation] = Field(default_factory=list)
    processing_ms: float = 0.0


class SearchablePdfPageInput(BaseModel):
    """One reconstructed page image plus its coordinate-aligned text layer for PDF generation."""

    page_id: str
    page_number: int = Field(ge=1)
    version_id: str
    image_storage_key: str
    text_regions: list[PageOcrTextRegion] = Field(default_factory=list)


class SearchablePdfResult(BaseModel):
    """Generated searchable PDF provenance with original image preservation metadata."""

    algorithm_version: str = PHASE19_VERSION
    output_storage_key: str
    file_name: str
    file_size_bytes: int
    file_sha256: str
    page_count: int
    indexed_region_count: int
    original_image_layer_preserved: bool = True
    processing_ms: float = 0.0
