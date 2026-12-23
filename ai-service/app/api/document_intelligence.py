"""Internal HTTP API endpoints for Phase 19 extraction, searchable PDF, full-text search & Q&A."""

from __future__ import annotations

import time

from fastapi import APIRouter, Depends, HTTPException, status
from pydantic import BaseModel, Field

from app.document_intelligence import (
    DocumentQaResult,
    ExtractedTableRecord,
    # Ollama (Option 2) disabled for now:
    # LocalLlmStatusResult,
    # LocalTextRecoveryResult,
    PageDocumentIntelligencePayload,
    PageOcrTextRegion,
    PositionedFragmentOcrInput,
    ProjectSearchResult,
    SearchablePdfPageInput,
    SearchablePdfResult,
    answer_grounded_question,
    build_searchable_pdf_bytes,
    # check_local_llm_status,
    compute_pdf_sha256,
    extract_page_intelligence,
    # recover_text_with_local_llm,
    search_project_regions,
)
from app.storage import ObjectStorageProtocol, get_object_storage

router = APIRouter(prefix="/api/v1/intelligence", tags=["Document Intelligence & Search"])


class ExtractPageIntelligenceApiRequest(BaseModel):
    page_id: str
    page_number: int = Field(default=1, ge=1)
    fragments: list[PositionedFragmentOcrInput] = Field(default_factory=list)
    prior_corrections: dict[str, list[str | None]] = Field(default_factory=dict)


class SearchRegionsApiRequest(BaseModel):
    project_id: str
    query: str
    regions: list[PageOcrTextRegion] = Field(default_factory=list)
    limit: int = Field(default=25, ge=1, le=200)


class DocumentQaApiRequest(BaseModel):
    project_id: str
    question: str
    regions: list[PageOcrTextRegion] = Field(default_factory=list)
    tables: list[ExtractedTableRecord] = Field(default_factory=list)


class GenerateSearchablePdfApiRequest(BaseModel):
    project_id: str = Field(..., min_length=1)
    export_id: str = Field(..., min_length=1)
    pages: list[SearchablePdfPageInput] = Field(..., min_length=1)
    dpi: int = Field(default=150, ge=72, le=600)


# Ollama (Option 2) endpoints disabled for now — uncomment to re-enable local offline text recovery:
# class RecoverTextApiRequest(BaseModel):
#     image_storage_key: str = Field(..., min_length=1)
#     ocr_text: str = ""
#     model_override: str | None = None
#
#
# @router.get("/local-llm/status", response_model=LocalLlmStatusResult)
# def local_llm_status(model: str | None = None) -> LocalLlmStatusResult:
#     return check_local_llm_status(model_name=model)
#
#
# @router.post("/recover-text", response_model=LocalTextRecoveryResult)
# def recover_text(
#     request: RecoverTextApiRequest,
#     storage: ObjectStorageProtocol = Depends(get_object_storage),
# ) -> LocalTextRecoveryResult:
#     try:
#         img_bytes = storage.get_object_bytes(request.image_storage_key)
#     except Exception as exc:
#         raise HTTPException(
#             status_code=status.HTTP_404_NOT_FOUND,
#             detail=f"Source image '{request.image_storage_key}' not found in storage.",
#         ) from exc
#     return recover_text_with_local_llm(
#         image_bytes=img_bytes,
#         ocr_text=request.ocr_text,
#         model_override=request.model_override,
#     )


@router.post("/extract-page", response_model=PageDocumentIntelligencePayload)
def extract_page(request: ExtractPageIntelligenceApiRequest) -> PageDocumentIntelligencePayload:
    corr: dict[str, tuple[str, str | None]] = {
        k: (str(v[0] or ""), str(v[1]) if len(v) > 1 and v[1] is not None else None)
        for k, v in request.prior_corrections.items()
        if v and v[0] is not None
    }
    return extract_page_intelligence(
        page_id=request.page_id,
        page_number=request.page_number,
        fragments=request.fragments,
        prior_corrections=corr,
    )


@router.post("/search", response_model=ProjectSearchResult)
def search_regions(request: SearchRegionsApiRequest) -> ProjectSearchResult:
    return search_project_regions(
        project_id=request.project_id,
        query=request.query,
        regions=request.regions,
        limit=request.limit,
    )


@router.post("/qa", response_model=DocumentQaResult)
def document_qa(request: DocumentQaApiRequest) -> DocumentQaResult:
    return answer_grounded_question(
        project_id=request.project_id,
        question=request.question,
        regions=request.regions,
        tables=request.tables,
    )


@router.post("/searchable-pdf", response_model=SearchablePdfResult)
def generate_searchable_pdf(
    request: GenerateSearchablePdfApiRequest,
    storage: ObjectStorageProtocol = Depends(get_object_storage),
) -> SearchablePdfResult:
    t0 = time.perf_counter()
    ordered = sorted(request.pages, key=lambda p: (p.page_number, p.page_id))
    pages_payload: list[tuple[bytes, list[PageOcrTextRegion]]] = []

    for pg in ordered:
        try:
            img_bytes = storage.get_object_bytes(pg.image_storage_key)
        except Exception as exc:
            raise HTTPException(
                status_code=status.HTTP_404_NOT_FOUND,
                detail=f"Source composite '{pg.image_storage_key}' not found in storage.",
            ) from exc
        pages_payload.append((img_bytes, pg.text_regions))

    pdf_bytes, region_cnt = build_searchable_pdf_bytes(pages_payload, dpi=request.dpi)
    out_key = f"projects/{request.project_id}/exports/{request.export_id}/searchable_document.pdf"
    storage.put_object_bytes(out_key, pdf_bytes, "application/pdf")

    return SearchablePdfResult(
        output_storage_key=out_key,
        file_name=f"paperrebuild_searchable_{request.export_id[:8]}.pdf",
        file_size_bytes=len(pdf_bytes),
        file_sha256=compute_pdf_sha256(pdf_bytes),
        page_count=len(ordered),
        indexed_region_count=region_cnt,
        original_image_layer_preserved=True,
        processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
    )
