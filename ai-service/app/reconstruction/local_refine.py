"""Local 2-opt detach-and-reinsert repair and cross-component merge pass for arbitrary-N layouts."""

from __future__ import annotations

import math

from app.reconstruction.dsu import RigidDSU
from app.reconstruction.graph import GraphEdge, RelationshipGraph
from app.reconstruction.layout_score import score_layout_state
from app.reconstruction.models import SolverConfig
from app.reconstruction.transforms import Pose2D


def _build_dsu_excluding_node(
    source: RigidDSU,
    drop_nid: str,
    graph: RelationshipGraph,
    config: SolverConfig,
) -> RigidDSU:
    """Rebuild a clean RigidDSU keeping all active edges except those incident to `drop_nid`."""
    rebuilt = RigidDSU(nodes_map=graph.nodes)
    # Restore locked anchors from source verbatim.
    for lid in sorted(source.locked_ids):
        pose = source.locked_world_pose[lid]
        rebuilt.parent[lid] = lid
        rebuilt.members[lid] = [lid]
        rebuilt.pose_from_root[lid] = Pose2D(0.0, 0.0, 0.0, 1.0)
        rebuilt.locked_ids.add(lid)
        rebuilt.locked_roots.add(lid)
        rebuilt.locked_world_pose[lid] = pose
        rebuilt.node_confidence[lid] = 1.0

    for edge in source.active_edges:
        if edge.a_id == drop_nid or edge.b_id == drop_nid:
            continue
        rebuilt.try_merge(edge, config, record_contradiction=False)
    return rebuilt


def _is_leaf_node(nid: str, active_edges: list[GraphEdge]) -> bool:
    deg = sum(1 for e in active_edges if e.a_id == nid or e.b_id == nid)
    return deg <= 1


def _score_dsu(
    dsu: RigidDSU,
    graph: RelationshipGraph,
    ambiguous_match_ids: set[str],
) -> float:
    poses, polys, comp_of = dsu.materialize_world_state(promote_isolated=False)
    if not poses:
        return 0.0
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


def _anchor_free(
    dsu: RigidDSU,
    nid: str,
    anchor: tuple[float, float],
    seam_len: float,
) -> bool:
    min_sep = min(40.0, max(8.0, 0.25 * seam_len))
    for ux, uy in dsu.used_anchors.get(nid, ()):
        if math.hypot(ux - anchor[0], uy - anchor[1]) <= min_sep:
            return False
    return True


def repair_dsu_with_2opt(
    dsu: RigidDSU,
    graph: RelationshipGraph,
    config: SolverConfig,
    ambiguous_match_ids: set[str] | None = None,
    max_passes: int | None = None,
) -> tuple[RigidDSU, bool]:
    """Deterministically rescue unplaced nodes and relocate suboptimal unlocked leaves.

    Returns `(improved_dsu, changed_flag)`.
    """
    if not getattr(config, "enable_local_repair", True):
        return dsu, False

    n = len(graph.nodes)
    if n < 2:
        return dsu, False

    amb_set = ambiguous_match_ids or set()
    defer_outer = bool(getattr(config, "defer_ambiguous_outer_bridges", False))
    passes = max_passes if max_passes is not None else (3 if n <= 12 else (2 if n <= 50 else 1))

    current = dsu.clone()
    best_score = _score_dsu(current, graph, amb_set)
    changed_any = False

    for _pass_idx in range(passes):
        improved_this_pass = False

        # Step A: Rescue any currently unplaced / singleton nodes using the best non-overlapping edge.
        for nid in sorted(graph.nodes):
            if current.is_joined(nid):
                continue
            best_cand: tuple[float, RigidDSU] | None = None
            for edge in graph.adjacency.get(nid, ()):
                if edge.score < config.min_edge_score and edge.status != "accepted":
                    continue
                if defer_outer and edge.match_id in amb_set and edge.status != "accepted":
                    continue
                other_id = edge.b_id if edge.a_id == nid else edge.a_id
                if not current.is_joined(other_id):
                    continue
                other_anchor = edge.anchor_a_xy if other_id == edge.a_id else edge.anchor_b_xy
                if not _anchor_free(current, other_id, other_anchor, edge.seam_length_px):
                    continue
                trial = current.clone()
                ok, _ = trial.try_merge(edge, config, record_contradiction=False)
                if not ok:
                    continue
                sc = _score_dsu(trial, graph, amb_set)
                if sc > best_score + 1e-4 and (best_cand is None or sc > best_cand[0] + 1e-5):
                    best_cand = (sc, trial)
            if best_cand is not None:
                best_score, current = best_cand
                improved_this_pass = True
                changed_any = True

        # Step B: For small/medium N, try detaching low-confidence unlocked leaf nodes and re-inserting elsewhere.
        if n <= 50:
            suspect_leaves = [
                nid
                for nid in sorted(graph.nodes)
                if nid not in current.locked_ids
                and current.is_joined(nid)
                and _is_leaf_node(nid, current.active_edges)
                and current.node_confidence.get(nid, 0.5) < 0.80
                and len(graph.adjacency.get(nid, ())) >= 2
            ]
            for nid in suspect_leaves:
                # Never detach a user-accepted edge.
                inc_active = [e for e in current.active_edges if e.a_id == nid or e.b_id == nid]
                if any(e.status == "accepted" for e in inc_active):
                    continue
                cur_edge_ids = {e.match_id for e in inc_active}
                base_without = _build_dsu_excluding_node(current, nid, graph, config)
                best_swap: tuple[float, RigidDSU] | None = None
                for edge in graph.adjacency.get(nid, ()):
                    if edge.match_id in cur_edge_ids:
                        continue
                    if edge.score < config.min_edge_score and edge.status != "accepted":
                        continue
                    if defer_outer and edge.match_id in amb_set and edge.status != "accepted":
                        continue
                    other_id = edge.b_id if edge.a_id == nid else edge.a_id
                    if not base_without.is_joined(other_id):
                        continue
                    trial = base_without.clone()
                    ok, _ = trial.try_merge(edge, config, record_contradiction=False)
                    if not ok:
                        continue
                    sc = _score_dsu(trial, graph, amb_set)
                    if sc > best_score + 0.005 and (best_swap is None or sc > best_swap[0] + 1e-5):
                        best_swap = (sc, trial)
                if best_swap is not None:
                    best_score, current = best_swap
                    improved_this_pass = True
                    changed_any = True

        # Step C: Merge remaining multi-node disconnected components via strongest non-ambiguous edge.
        if len(current.members) >= 2:
            for edge in graph.edges:
                if edge.match_id in current.active_match_ids:
                    continue
                if edge.score < config.min_edge_score and edge.status != "accepted":
                    continue
                if defer_outer and edge.match_id in amb_set and edge.status != "accepted":
                    continue
                ra = current.ensure_node(edge.a_id)
                rb = current.ensure_node(edge.b_id)
                if ra == rb:
                    continue
                if not (current.is_joined(edge.a_id) and current.is_joined(edge.b_id)):
                    continue
                trial = current.clone()
                ok, _ = trial.try_merge(edge, config, record_contradiction=False)
                if not ok:
                    continue
                sc = _score_dsu(trial, graph, amb_set)
                if sc > best_score + 1e-4:
                    best_score = sc
                    current = trial
                    improved_this_pass = True
                    changed_any = True
                    break

        if not improved_this_pass:
            break

    # Final pass: attach verified cycle edges for accurate residual & loop refinement reporting.
    for edge in graph.edges:
        if edge.match_id in current.active_match_ids:
            continue
        if defer_outer and edge.match_id in amb_set and edge.status != "accepted":
            continue
        if edge.a_id in current.parent and edge.b_id in current.parent:
            if current.find(edge.a_id) == current.find(edge.b_id):
                current.try_merge(edge, config, record_contradiction=True)

    return current, changed_any
