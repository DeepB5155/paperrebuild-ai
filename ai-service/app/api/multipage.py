"""Internal HTTP API endpoint for Phase 16 multi-page clustering and sequence suggestions."""

from __future__ import annotations

import logging

from fastapi import APIRouter, HTTPException
from pydantic import BaseModel, Field

from app.config import get_settings
from app.multipage import MultiPageConfig, MultiPageIntelligenceResult, analyze_multi_page_documents
from app.multipage.models import MultiPageFragmentInput

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/multipage", tags=["Multi-Page Intelligence"])


class AnalyzeMultiPageApiRequest(BaseModel):
    """Cluster fragments into candidate pages, infer ordering, and surface explainable clues."""

    fragments: list[MultiPageFragmentInput]
    config: MultiPageConfig = Field(default_factory=MultiPageConfig)


@router.post("/analyze", response_model=MultiPageIntelligenceResult)
def analyze_multipage(request: AnalyzeMultiPageApiRequest) -> MultiPageIntelligenceResult:
    """Group fragments across candidate pages and infer ordering with confidence & clues."""
    max_frags = get_settings().max_fragments_per_job
    if len(request.fragments) > max_frags:
        raise HTTPException(
            status_code=400,
            detail={
                "errorCode": "RESOURCE_LIMIT_EXCEEDED",
                "message": f"Fragment count {len(request.fragments)} exceeds configured limit of {max_frags}.",
            },
        )
    result = analyze_multi_page_documents(request.fragments, request.config)
    logger.info(
        "Multi-page analysis completed: total=%d clusters=%d assigned=%d unassigned=%d ms=%.1f",
        result.diagnostics.total_fragments,
        result.diagnostics.cluster_count,
        result.diagnostics.assigned_count,
        result.diagnostics.unassigned_count,
        result.processing_ms,
    )
    return result
