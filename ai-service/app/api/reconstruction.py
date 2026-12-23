"""Internal HTTP API endpoint for Phase 10 global reconstruction layout solving."""

from __future__ import annotations

import logging

from fastapi import APIRouter, HTTPException
from pydantic import BaseModel, Field

from app.config import get_settings
from app.reconstruction import (
    GlobalSolveResult,
    LockedPlacementAnchor,
    PageDimensionHint,
    SolverCandidateEdge,
    SolverConfig,
    SolverFragmentNode,
    solve_global_layout,
)

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/reconstruction", tags=["Reconstruction"])


class SolveLayoutApiRequest(BaseModel):
    """Solve global fragment layout poses and solver diagnostics from pairwise candidate edges."""

    fragments: list[SolverFragmentNode]
    edges: list[SolverCandidateEdge] = Field(default_factory=list)
    locked_anchors: list[LockedPlacementAnchor] = Field(default_factory=list)
    page_hint: PageDimensionHint | None = None
    config: SolverConfig = Field(default_factory=SolverConfig)


@router.post("/solve", response_model=GlobalSolveResult)
def solve_layout(request: SolveLayoutApiRequest) -> GlobalSolveResult:
    """Compute deterministic global fragment layout, contradiction report, and alternatives."""
    max_frags = get_settings().max_fragments_per_job
    if len(request.fragments) > max_frags:
        raise HTTPException(
            status_code=400,
            detail={
                "errorCode": "RESOURCE_LIMIT_EXCEEDED",
                "message": f"Fragment count {len(request.fragments)} exceeds configured limit of {max_frags}.",
            },
        )
    result = solve_global_layout(
        nodes=request.fragments,
        edges=request.edges,
        locked_anchors=request.locked_anchors,
        page_hint=request.page_hint,
        config=request.config,
    )
    logger.info(
        "Global solver finished: nodes=%d placed=%d unplaced=%d comps=%d contradictions=%d ms=%.1f",
        result.diagnostics.nodes_total,
        result.diagnostics.placed_count,
        result.diagnostics.unplaced_count,
        result.diagnostics.component_count,
        result.diagnostics.cycle_contradictions + result.diagnostics.overlap_conflicts,
        result.processing_ms,
    )
    return result
