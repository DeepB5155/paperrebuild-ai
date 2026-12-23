"""Phase 19 document intelligence, searchable OCR layer, table extraction, searchable PDF & Q&A."""

from app.document_intelligence.extractor import (
    extract_page_intelligence,
    extract_tables_from_regions,
    suggest_document_category,
)
# Ollama (Option 2) disabled for now — uncomment to re-enable:
# from app.document_intelligence.local_text_recovery import (
#     LocalLlmStatusResult,
#     LocalTextRecoveryResult,
#     TextRecoveryChangeItem,
#     check_local_llm_status,
#     recover_text_with_local_llm,
# )
from app.document_intelligence.models import (
    PHASE19_VERSION,
    DocumentCategorizationSuggestion,
    DocumentQaResult,
    ExtractedTableCell,
    ExtractedTableRecord,
    GroundedCitation,
    PageDocumentIntelligencePayload,
    PageOcrTextRegion,
    PositionedFragmentOcrInput,
    ProjectSearchResult,
    SearchablePdfPageInput,
    SearchablePdfResult,
    SearchHitItem,
)
from app.document_intelligence.search_qa import answer_grounded_question, search_project_regions
from app.document_intelligence.searchable_pdf import build_searchable_pdf_bytes, compute_pdf_sha256

__all__ = [
    "PHASE19_VERSION",
    "DocumentCategorizationSuggestion",
    "DocumentQaResult",
    "ExtractedTableCell",
    "ExtractedTableRecord",
    "GroundedCitation",
    # "LocalLlmStatusResult",
    # "LocalTextRecoveryResult",
    "PageDocumentIntelligencePayload",
    "PageOcrTextRegion",
    "PositionedFragmentOcrInput",
    "ProjectSearchResult",
    "SearchHitItem",
    "SearchablePdfPageInput",
    "SearchablePdfResult",
    # "TextRecoveryChangeItem",
    "answer_grounded_question",
    "build_searchable_pdf_bytes",
    # "check_local_llm_status",
    "compute_pdf_sha256",
    "extract_page_intelligence",
    "extract_tables_from_regions",
    # "recover_text_with_local_llm",
    "search_project_regions",
    "suggest_document_category",
]
