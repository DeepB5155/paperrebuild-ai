"""Internal HTTP API endpoints for Phase 18 large-scale matching, hierarchical solving & benchmarks."""

from __future__ import annotations

import logging
import tracemalloc

from fastapi import APIRouter, HTTPException, Query

from app.config import get_settings
from app.large_scale import (
    LargeScaleMatchAndSolveRequest,
    LargeScaleSolveResponse,
    Phase18StressReport,
    run_scale_stress_benchmark,
    solve_large_scale_hierarchical,
)
from app.matching.pipeline import run_pairwise_matching
from app.reconstruction.models import SolverCandidateEdge, SolverFragmentNode

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/scale", tags=["Large-Scale Reconstruction"])


@router.post("/match-and-solve", response_model=LargeScaleSolveResponse)
def match_and_solve_large_scale(request: LargeScaleMatchAndSolveRequest) -> LargeScaleSolveResponse:
    """Run coarse-to-fine matching + staged hierarchical / incremental solving up to max_fragments_per_job."""
    max_frags = get_settings().max_fragments_per_job
    if len(request.fragments) > max_frags:
        raise HTTPException(
            status_code=400,
            detail={
                "errorCode": "RESOURCE_LIMIT_EXCEEDED",
                "message": f"Fragment count {len(request.fragments)} exceeds configured limit of {max_frags}.",
            },
        )

    tracemalloc.start()
    try:
        m_res = run_pairwise_matching(request.fragments, request.matching_config)

        nodes = request.nodes or [
            SolverFragmentNode(
                fragment_id=f.fragment_id,
                fragment_code=f.fragment_code,
                width=max(1, f.geometry.width),
                height=max(1, f.geometry.height),
                area_px=max(1.0, f.geometry.area_px),
                boundary_polygon=f.boundary_polygon or f.geometry.corners,
                is_verified=True,
            )
            for f in request.fragments
        ]

        edges = list(request.existing_edges) + [
            SolverCandidateEdge(
                match_id=f"scale-{idx}",
                fragment_a_id=c.fragment_a_id,
                fragment_b_id=c.fragment_b_id,
                score=c.score,
                status="proposed",
                confidence_tier=c.score_breakdown.confidence_tier,
                relative_rotation_deg=c.transform.relative_rotation_deg,
                translation_xy=c.transform.translation_xy,
                anchor_a_xy=c.transform.anchor_a_xy,
                anchor_b_xy=c.transform.anchor_b_xy,
                seam_length_px=c.transform.seam_length_px,
                overlap_penalty_ratio=c.transform.overlap_penalty_ratio,
            )
            for idx, c in enumerate(m_res.candidates)
        ]

        solve_res, h_rep = solve_large_scale_hierarchical(
            nodes=nodes,
            candidate_edges=edges,
            locked_anchors=request.locked_anchors,
            page_hint=request.page_hint,
            solver_config=request.solver_config,
            hierarchical_config=request.hierarchical_config,
            incremental_delta=request.incremental_delta,
        )
        _, peak_bytes = tracemalloc.get_traced_memory()
    finally:
        tracemalloc.stop()

    logger.info(
        "Large-scale solve completed: fragments=%d filtered=%d candidates=%d placed=%d matchMs=%.1f solveMs=%.1f",
        len(request.fragments),
        m_res.pairs_filtered_out,
        len(m_res.candidates),
        len(solve_res.placements),
        m_res.processing_ms,
        h_rep.solve_ms,
    )
    return LargeScaleSolveResponse(
        fragment_count=len(request.fragments),
        pairs_considered=m_res.pairs_considered,
        pairs_filtered_out=m_res.pairs_filtered_out,
        candidates_retained=len(m_res.candidates),
        matching_ms=m_res.processing_ms,
        solve_result=solve_res,
        hierarchical_report=h_rep,
        peak_memory_mb=round(peak_bytes / (1024 * 1024), 3),
    )


@router.get("/stress-report", response_model=Phase18StressReport)
def get_scale_stress_report(
    scales: str = Query(default="200,500,1000"),
) -> Phase18StressReport:
    """Run or return cached 200, 500, and 1,000+ fragment stress-test & GPU evaluation metrics."""
    try:
        parsed = tuple(sorted({max(10, min(2500, int(s.strip()))) for s in scales.split(",") if s.strip()}))
    except ValueError as exc:
        raise HTTPException(status_code=400, detail="Invalid scales query format; expected comma-separated ints.") from exc
    if not parsed:
        parsed = (200, 500, 1000)
    return run_scale_stress_benchmark(parsed)
