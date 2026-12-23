"""Internal HTTP API endpoint for Phase 9 pairwise fragment matching."""

from __future__ import annotations

import logging

from fastapi import APIRouter, HTTPException
from pydantic import BaseModel, Field

from app.config import get_settings
from app.matching import MatchingConfig, MatchingRunResult, run_pairwise_matching
from app.matching.models import FragmentMatchInput

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/matching", tags=["Matching"])


class MatchPageApiRequest(BaseModel):
    """Run pairwise candidate filtering and scoring over extracted fragment features."""

    fragments: list[FragmentMatchInput]
    config: MatchingConfig = Field(default_factory=MatchingConfig)


@router.post("/run", response_model=MatchingRunResult)
def run_matching(request: MatchPageApiRequest) -> MatchingRunResult:
    """Compute Top-K candidate fragment pairs with transparent breakdowns and transforms."""
    max_frags = get_settings().max_fragments_per_job
    if len(request.fragments) > max_frags:
        raise HTTPException(
            status_code=400,
            detail={
                "errorCode": "RESOURCE_LIMIT_EXCEEDED",
                "message": f"Fragment count {len(request.fragments)} exceeds configured limit of {max_frags}.",
            },
        )
    result = run_pairwise_matching(request.fragments, request.config)
    logger.info(
        "Pairwise matching finished: fragments=%d pairs=%d filtered=%d candidates=%d ms=%.1f",
        result.fragment_count,
        result.pairs_considered,
        result.pairs_filtered_out,
        len(result.candidates),
        result.processing_ms,
    )
    return result
