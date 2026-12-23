"""Phase 10 global reconstruction relationship graph, solver, and diagnostics."""

from app.reconstruction.models import (
    SOLVER_VERSION,
    AlternativeLayoutSummary,
    CanvasBounds,
    ConnectedComponentGroup,
    ContradictionRecord,
    GlobalSolveResult,
    LockedPlacementAnchor,
    PageDimensionHint,
    PlacedFragmentPose,
    SolverCandidateEdge,
    SolverConfig,
    SolverDiagnostics,
    SolverFragmentNode,
    UnplacedFragmentInfo,
)
from app.reconstruction.solver import solve_global_layout

__all__ = [
    "SOLVER_VERSION",
    "AlternativeLayoutSummary",
    "CanvasBounds",
    "ConnectedComponentGroup",
    "ContradictionRecord",
    "GlobalSolveResult",
    "LockedPlacementAnchor",
    "PageDimensionHint",
    "PlacedFragmentPose",
    "SolverCandidateEdge",
    "SolverConfig",
    "SolverDiagnostics",
    "SolverFragmentNode",
    "UnplacedFragmentInfo",
    "solve_global_layout",
]
