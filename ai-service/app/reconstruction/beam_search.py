"""Adaptive N-piece Beam Search over Kruskal-prioritized edges using RigidDSU."""

from __future__ import annotations

import time
from dataclasses import dataclass

from app.reconstruction.dsu import RigidDSU
from app.reconstruction.graph import GraphEdge, RelationshipGraph
from app.reconstruction.layout_score import score_layout_state
from app.reconstruction.models import LockedPlacementAnchor, SolverConfig


@dataclass
class BeamCandidate:
    """One ranked layout hypothesis produced by adaptive beam search."""

    dsu: RigidDSU
    energy: float
    strategy_label: str


def choose_adaptive_strategy(node_count: int, config: SolverConfig) -> tuple[int, str, int]:
    """Select `(effective_beam_width, strategy_label, max_branch_edges)` dynamically for any N."""
    if node_count <= 1:
        return 1, "single", 0

    explicit_w = int(getattr(config, "beam_width", 0) or 0)
    if explicit_w > 0:
        branch_cap = 4 if node_count <= 12 else (3 if node_count <= 50 else 2)
        return min(16, explicit_w), f"beam_dsu(w={min(16, explicit_w)})", branch_cap

    if node_count <= 12:
        return 8, "beam_dsu(w=8)", 4
    if node_count <= 50:
        return 4, "beam_dsu(w=4)", 3
    return 1, "kruskal_dsu", 1


def _quick_state_score(
    dsu: RigidDSU,
    graph: RelationshipGraph,
    ambiguous_match_ids: set[str],
) -> float:
    poses, polys, comp_of = dsu.materialize_world_state(promote_isolated=False)
    if not poses:
        return 0.0
    # Use a fast lightweight score during inner beam steps (still measures coverage, seam, rect, cycles).
    return score_layout_state(
        nodes_map=graph.nodes,
        poses=poses,
        polys=polys,
        comp_of=comp_of,
        active_edges=dsu.active_edges,
        contradictions=dsu.contradictions,
        ambiguous_match_ids=ambiguous_match_ids,
        node_confidence=dsu.node_confidence,
    ).total


def _is_edge_contested(
    edge: GraphEdge,
    graph: RelationshipGraph,
    ambiguous_match_ids: set[str],
) -> bool:
    if edge.status == "accepted":
        return False
    if edge.match_id in ambiguous_match_ids:
        return True
    if edge.score < 0.85:
        return True
    for endpoint in (edge.a_id, edge.b_id):
        for rival in graph.adjacency.get(endpoint, ()):
            if rival.match_id != edge.match_id and abs(rival.score - edge.score) <= 0.14:
                return True
    return False


def run_adaptive_beam_search(
    graph: RelationshipGraph,
    locked_anchors: list[LockedPlacementAnchor],
    config: SolverConfig,
    ambiguous_match_ids: set[str] | None = None,
) -> tuple[list[BeamCandidate], str]:
    """Run deterministic Beam Search + RigidDSU across edges sorted by priority and seam quality."""
    amb_set = ambiguous_match_ids or set()
    n = len(graph.nodes)
    beam_width, strategy_label, _ = choose_adaptive_strategy(n, config)

    # Order edges: accepted joins first, torn-to-torn seams before ambiguous outer margins, then score desc.
    defer_outer = bool(getattr(config, "defer_ambiguous_outer_bridges", False))
    candidate_edges = [
        e for e in graph.edges if (not defer_outer or e.match_id not in amb_set or e.status == "accepted")
    ]
    if not candidate_edges:
        candidate_edges = list(graph.edges)

    ordered_edges = sorted(
        candidate_edges,
        key=lambda e: (
            0 if e.status == "accepted" else 1,
            1 if e.match_id in amb_set else 0,
            -e.priority,
            -e.score,
            e.match_id,
        ),
    )

    root_dsu = RigidDSU(nodes_map=graph.nodes)
    if locked_anchors:
        root_dsu.seed_locked_anchors(locked_anchors, config)

    beam: list[tuple[float, tuple[str, ...], RigidDSU]] = [(0.0, root_dsu.signature(), root_dsu)]
    deadline = time.perf_counter() + (max(250, int(getattr(config, "max_solve_time_ms", 3000))) / 1000.0) * 0.65

    for edge in ordered_edges:
        if edge.status != "accepted" and edge.score < config.min_edge_score:
            continue

        # Time budget safeguard for very dense graphs (keeps deterministic partial result).
        effective_width = 1 if time.perf_counter() >= deadline else beam_width

        next_pool: dict[tuple[str, ...], tuple[float, RigidDSU]] = {}
        contested = _is_edge_contested(edge, graph, amb_set)

        for cur_score, cur_sig, state in beam:
            # Skip merging two completely fresh nodes if the edge is below min_anchor_score and not accepted.
            a_in = state.is_joined(edge.a_id)
            b_in = state.is_joined(edge.b_id)
            if not a_in and not b_in and edge.status != "accepted" and edge.score < config.min_anchor_score:
                next_pool.setdefault(cur_sig, (cur_score, state))
                continue

            # Branch 1: Attempt accepting this edge.
            accepted_state = state.clone()
            ok, reason = accepted_state.try_merge(edge, config, record_contradiction=True)
            if ok:
                sig_acc = accepted_state.signature()
                if sig_acc not in next_pool:
                    sc_acc = _quick_state_score(accepted_state, graph, amb_set)
                    next_pool[sig_acc] = (sc_acc, accepted_state)
            elif reason == "overlap_conflict" and effective_width == 1:
                # Preserve overlap contradiction diagnostics in single-beam fast path.
                next_pool[cur_sig] = (cur_score, accepted_state)
                continue

            # Branch 2: Skip this edge only when contested (or merge failed) and beam allows branching.
            if (contested or not ok) and (effective_width > 1 or not ok):
                prev = next_pool.get(cur_sig)
                if prev is None or cur_score > prev[0]:
                    # Keep contradiction info only when merge was rejected due to overlap/cycle conflict.
                    next_pool[cur_sig] = (cur_score, accepted_state if (not ok and reason in ("overlap_conflict", "cycle_mismatch", "locked_conflict")) else state)

        if not next_pool:
            break

        # Prune to top-K states deterministically by descending score, then signature.
        ranked = sorted(next_pool.items(), key=lambda kv: (-kv[1][0], kv[0]))[:effective_width]
        beam = [(val[0], sig, val[1]) for sig, val in ranked]

        # Early exit if all fragments belong to a single fully-connected cluster and no more cycles help.
        if effective_width == 1:
            single = beam[0][2]
            if len(single.members) == 1 and len(next(iter(single.members.values()))) == n:
                # Keep checking a few high-value cycle edges for residual checks, skip weak noise.
                if edge.score < 0.60 and edge.status != "accepted":
                    break

    candidates = [BeamCandidate(dsu=st, energy=sc, strategy_label=strategy_label) for sc, _sig, st in beam]
    return candidates, strategy_label
