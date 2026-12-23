"""Hierarchical staged graph solving and incremental subgraph recomputation (Phase 18)."""

from __future__ import annotations

import time
from collections import deque

from app.large_scale.models import (
    HierarchicalSolveConfig,
    HierarchicalStageReport,
    IncrementalDeltaInput,
)
from app.reconstruction.models import (
    GlobalSolveResult,
    LockedPlacementAnchor,
    PageDimensionHint,
    SolverCandidateEdge,
    SolverConfig,
    SolverFragmentNode,
)
from app.reconstruction.solver import solve_global_layout


def _find_connected_components(
    node_ids: list[str],
    edges: list[SolverCandidateEdge],
) -> list[set[str]]:
    adj: dict[str, list[str]] = {nid: [] for nid in node_ids}
    for e in edges:
        if e.status == "rejected":
            continue
        if e.fragment_a_id in adj and e.fragment_b_id in adj:
            adj[e.fragment_a_id].append(e.fragment_b_id)
            adj[e.fragment_b_id].append(e.fragment_a_id)

    visited: set[str] = set()
    comps: list[set[str]] = []
    for nid in node_ids:
        if nid in visited:
            continue
        comp: set[str] = set()
        q: deque[str] = deque([nid])
        visited.add(nid)
        while q:
            cur = q.popleft()
            comp.add(cur)
            for nxt in adj[cur]:
                if nxt not in visited:
                    visited.add(nxt)
                    q.append(nxt)
        comps.append(comp)
    return comps


def _partition_hierarchical_clusters(
    nodes: list[SolverFragmentNode],
    edges: list[SolverCandidateEdge],
    cfg: HierarchicalSolveConfig,
) -> tuple[dict[str, int], int, int]:
    """Deterministically group nodes into bounded Stage-1 clusters, returning cluster map + counts."""
    parent = {n.fragment_id: n.fragment_id for n in nodes}
    size = {n.fragment_id: 1 for n in nodes}

    def find(x: str) -> str:
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = parent[x]
        return x

    def union(a: str, b: str) -> bool:
        ra, rb = find(a), find(b)
        if ra == rb:
            return False
        if size[ra] + size[rb] > cfg.cluster_max_size:
            return False
        if size[ra] < size[rb]:
            ra, rb = rb, ra
        parent[rb] = ra
        size[ra] += size[rb]
        return True

    # Deterministic descending strong-edge merge for tight Stage-1 local assemblies
    strong_edges = sorted(
        (
            e
            for e in edges
            if e.status != "rejected" and (e.status == "accepted" or e.score >= cfg.stage1_min_edge_score)
        ),
        key=lambda e: (-float(e.score), e.match_id),
    )
    for e in strong_edges:
        if e.fragment_a_id in parent and e.fragment_b_id in parent:
            union(e.fragment_a_id, e.fragment_b_id)

    cluster_ids: dict[str, int] = {}
    root_to_cid: dict[str, int] = {}
    for nid in sorted(parent):
        r = find(nid)
        if r not in root_to_cid:
            root_to_cid[r] = len(root_to_cid)
        cluster_ids[nid] = root_to_cid[r]

    bridge_count = sum(
        1
        for e in edges
        if e.status != "rejected"
        and e.fragment_a_id in cluster_ids
        and e.fragment_b_id in cluster_ids
        and cluster_ids[e.fragment_a_id] != cluster_ids[e.fragment_b_id]
    )
    return cluster_ids, len(root_to_cid), bridge_count


def solve_large_scale_hierarchical(
    nodes: list[SolverFragmentNode],
    candidate_edges: list[SolverCandidateEdge],
    locked_anchors: list[LockedPlacementAnchor] | None = None,
    page_hint: PageDimensionHint | None = None,
    solver_config: SolverConfig | None = None,
    hierarchical_config: HierarchicalSolveConfig | None = None,
    incremental_delta: IncrementalDeltaInput | None = None,
) -> tuple[GlobalSolveResult, HierarchicalStageReport]:
    """Run staged hierarchical clustering or incremental subgraph solve deterministically."""
    t0 = time.perf_counter()
    s_cfg = solver_config or SolverConfig()
    h_cfg = hierarchical_config or HierarchicalSolveConfig()
    anchors = list(locked_anchors or [])
    max_dim = max((max(n.width, n.height) for n in nodes), default=120.0)
    cell_sz = round(max(80.0, float(max_dim) * 1.4), 1)

    # Incremental recomputation: pin unaffected prior components as locked anchors in O(1)
    reused_count = 0
    recomputed_count = len(nodes)
    incremental_used = False

    if (
        h_cfg.enable_incremental_reuse
        and incremental_delta is not None
        and incremental_delta.prior_placements
    ):
        prior_map = {p.fragment_id: p for p in incremental_delta.prior_placements}
        changed = set(incremental_delta.changed_fragment_ids)
        comps = _find_connected_components([n.fragment_id for n in nodes], candidate_edges)
        existing_anchor_ids = {a.fragment_id for a in anchors}
        clean_reused: set[str] = set()

        for comp in comps:
            if not (comp & changed) and comp.issubset(prior_map.keys()):
                clean_reused.update(comp)
                for fid in sorted(comp):
                    if fid not in existing_anchor_ids:
                        p = prior_map[fid]
                        anchors.append(
                            LockedPlacementAnchor(
                                fragment_id=fid,
                                x=p.x,
                                y=p.y,
                                rotation=p.rotation,
                                scale=p.scale,
                            )
                        )
                        existing_anchor_ids.add(fid)

        if clean_reused:
            incremental_used = True
            reused_count = len(clean_reused)
            recomputed_count = max(0, len(nodes) - reused_count)

    # Hierarchical Stage-1 intra-cluster + Stage-2 bridge edge prioritization
    stage1_clusters = 0
    stage2_bridges = 0
    hierarchical_used = False
    ordered_edges = list(candidate_edges)

    if h_cfg.enable_hierarchical_staging and candidate_edges:
        hierarchical_used = True
        cluster_map, stage1_clusters, stage2_bridges = _partition_hierarchical_clusters(nodes, candidate_edges, h_cfg)
        # Prioritize intra-cluster core edges before inter-cluster bridge edges cleanly
        ordered_edges.sort(
            key=lambda e: (
                0
                if cluster_map.get(e.fragment_a_id, -1) == cluster_map.get(e.fragment_b_id, -2)
                else 1,
                -float(e.score),
                e.match_id,
            )
        )

    solve_res = solve_global_layout(
        nodes=nodes,
        edges=ordered_edges,
        locked_anchors=anchors,
        page_hint=page_hint,
        config=s_cfg,
    )
    elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 2)

    if incremental_used:
        notes = list(solve_res.diagnostics.notes) + [
            f"incremental_recomputation:reused={reused_count},recomputed={recomputed_count}"
        ]
        solve_res = solve_res.model_copy(
            update={"diagnostics": solve_res.diagnostics.model_copy(update={"notes": notes})}
        )

    return solve_res, HierarchicalStageReport(
        hierarchical_staging_used=hierarchical_used,
        stage1_cluster_count=stage1_clusters,
        stage2_bridges_used=stage2_bridges,
        incremental_reuse_used=incremental_used,
        reused_fragment_count=reused_count,
        recomputed_fragment_count=recomputed_count,
        spatial_index_cell_size_px=cell_sz,
        solve_ms=elapsed_ms,
    )
