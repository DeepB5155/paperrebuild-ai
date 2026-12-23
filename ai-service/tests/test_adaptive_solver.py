"""Tests for the adaptive N-piece global solver (RigidDSU, Beam Search, 2-opt repair, Global Energy)."""

from __future__ import annotations

import math
import random
import time

import pytest

from app.reconstruction.beam_search import choose_adaptive_strategy
from app.reconstruction.dsu import RigidDSU
from app.reconstruction.graph import build_relationship_graph
from app.reconstruction.local_refine import repair_dsu_with_2opt
from app.reconstruction.models import (
    LockedPlacementAnchor,
    SolverCandidateEdge,
    SolverConfig,
    SolverFragmentNode,
)
from app.reconstruction.solver import solve_global_layout
from app.reconstruction.transforms import (
    Pose2D,
    compose_pose,
    invert_pose,
    polygon_overlap_ratio,
    transform_point,
    world_shapely_polygon,
)


def _make_arbitrary_sheet(
    piece_count: int,
    seed: int = 42,
    tile_w: int = 100,
    tile_h: int = 100,
) -> tuple[list[SolverFragmentNode], list[SolverCandidateEdge]]:
    """Build an arbitrary-N (including primes like 3, 5, 7, 13) torn-sheet puzzle with rotations."""
    rng = random.Random(seed + piece_count)
    cols = max(1, math.ceil(math.sqrt(piece_count)))
    coords: list[tuple[int, int]] = []
    for i in range(piece_count):
        coords.append((i // cols, i % cols))

    gt_poses: dict[str, Pose2D] = {}
    nodes: list[SolverFragmentNode] = []
    coord_to_id: dict[tuple[int, int], str] = {}

    for idx, (r, c) in enumerate(coords):
        fid = f"p{idx:03d}"
        coord_to_id[(r, c)] = fid
        rot = rng.choice([0.0, 90.0, -90.0, 180.0])
        cx = c * tile_w + tile_w * 0.5
        cy = r * tile_h + tile_h * 0.5
        rad = math.radians(rot)
        rx = math.cos(rad) * (tile_w * 0.5) - math.sin(rad) * (tile_h * 0.5)
        ry = math.sin(rad) * (tile_w * 0.5) + math.cos(rad) * (tile_h * 0.5)
        gt_poses[fid] = Pose2D(x=cx - rx, y=cy - ry, rotation_deg=rot, scale=1.0)
        nodes.append(
            SolverFragmentNode(
                fragment_id=fid,
                fragment_code=f"P01-F{idx + 1:04d}",
                width=tile_w,
                height=tile_h,
                area_px=float(tile_w * tile_h),
                boundary_polygon=[
                    [0.0, 0.0],
                    [float(tile_w), 0.0],
                    [float(tile_w), float(tile_h)],
                    [0.0, float(tile_h)],
                ],
            )
        )

    edges: list[SolverCandidateEdge] = []
    eid = 0
    for (r, c), a_id in coord_to_id.items():
        for dr, dc, seam_len, is_horiz in ((0, 1, float(tile_h), True), (1, 0, float(tile_w), False)):
            nb = (r + dr, c + dc)
            if nb not in coord_to_id:
                continue
            eid += 1
            b_id = coord_to_id[nb]
            world_mid = (
                ((c + 1) * float(tile_w), r * float(tile_h) + tile_h * 0.5)
                if is_horiz
                else (c * float(tile_w) + tile_w * 0.5, (r + 1) * float(tile_h))
            )
            pa, pb = gt_poses[a_id], gt_poses[b_id]
            rel = compose_pose(invert_pose(pa), pb)
            aa = transform_point(invert_pose(pa), world_mid)
            ab = transform_point(invert_pose(pb), world_mid)
            score = round(rng.uniform(0.76, 0.94), 3)
            edges.append(
                SolverCandidateEdge(
                    match_id=f"e-{eid:04d}",
                    fragment_a_id=a_id,
                    fragment_b_id=b_id,
                    score=score,
                    status="proposed",
                    confidence_tier="high" if score >= 0.8 else "medium",
                    relative_rotation_deg=round(rel.rotation_deg, 3),
                    translation_xy=[round(rel.x, 3), round(rel.y, 3)],
                    anchor_a_xy=[round(aa[0], 3), round(aa[1], 3)],
                    anchor_b_xy=[round(ab[0], 3), round(ab[1], 3)],
                    seam_length_px=seam_len,
                    overlap_penalty_ratio=0.0,
                )
            )

    return nodes, edges


@pytest.mark.parametrize("piece_count", [2, 3, 5, 7, 8, 12, 13, 16, 25])
def test_adaptive_solver_handles_arbitrary_random_n_deterministically(piece_count: int):
    """Any piece count (including primes 3, 5, 7, 13) solves with 100% coverage and zero overlap."""
    nodes, edges = _make_arbitrary_sheet(piece_count, seed=100)

    rng = random.Random(999 + piece_count)
    shuffled_nodes = list(nodes)
    shuffled_edges = list(edges)
    rng.shuffle(shuffled_nodes)
    rng.shuffle(shuffled_edges)

    res1 = solve_global_layout(nodes, edges, config=SolverConfig(strategy="auto"))
    res2 = solve_global_layout(shuffled_nodes, shuffled_edges, config=SolverConfig(strategy="auto"))

    assert res1.best_layout_index == 0
    assert res1.diagnostics.placed_count == piece_count
    assert res1.diagnostics.unplaced_count == 0
    assert res1.diagnostics.component_count == 1
    assert res1.diagnostics.overlap_conflicts == 0
    assert res1.diagnostics.mean_seam_residual_px < 1.5

    # Exact determinism across input permutations
    assert res1.diagnostics.placed_count == res2.diagnostics.placed_count
    assert res1.diagnostics.component_count == res2.diagnostics.component_count
    assert abs(res1.alternatives[0].global_energy_score - res2.alternatives[0].global_energy_score) < 1e-4

    # Check zero material overlap among all placed polygons
    node_map = {n.fragment_id: n for n in nodes}
    polys = [
        world_shapely_polygon(node_map[p.fragment_id], Pose2D(p.x, p.y, p.rotation, p.scale))
        for p in res1.placements
    ]
    for i in range(len(polys)):
        for j in range(i + 1, len(polys)):
            assert polygon_overlap_ratio(polys[i], polys[j]) <= 0.02


def test_beam_search_escapes_greedy_decoy_trap():
    """When the #1 edge is a decoy that blocks coverage, Beam Search skips it and beats greedy."""
    # True 2x2 grid: f1 f2 / f3 f4
    nodes = [
        SolverFragmentNode(fragment_id=f"f{i}", fragment_code=f"P01-F000{i}", width=100, height=100, area_px=10000.0)
        for i in range(1, 5)
    ]
    edges = [
        # Decoy #1 edge (score 0.94): places f2 far diagonally and occupies f1's right side improperly,
        # conflicting with the true compact 2x2 placement of f2 and f4.
        SolverCandidateEdge(
            match_id="m-decoy",
            fragment_a_id="f1",
            fragment_b_id="f2",
            score=0.94,
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[210.0, 0.0],
            anchor_a_xy=[100.0, 50.0],
            anchor_b_xy=[0.0, 50.0],
            seam_length_px=100.0,
            is_ambiguous_outer=True,
        ),
        # True compact edges forming a perfect 2x2 square (f1 at 0,0; f2 at 100,0; f3 at 0,100; f4 at 100,100)
        SolverCandidateEdge(
            match_id="m-12-true",
            fragment_a_id="f1",
            fragment_b_id="f2",
            score=0.84,
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[100.0, 0.0],
            anchor_a_xy=[100.0, 50.0],
            anchor_b_xy=[0.0, 50.0],
            seam_length_px=100.0,
        ),
        SolverCandidateEdge(
            match_id="m-13",
            fragment_a_id="f1",
            fragment_b_id="f3",
            score=0.83,
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[0.0, 100.0],
            anchor_a_xy=[50.0, 100.0],
            anchor_b_xy=[50.0, 0.0],
            seam_length_px=100.0,
        ),
        SolverCandidateEdge(
            match_id="m-34",
            fragment_a_id="f3",
            fragment_b_id="f4",
            score=0.82,
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[100.0, 0.0],
            anchor_a_xy=[100.0, 50.0],
            anchor_b_xy=[0.0, 50.0],
            seam_length_px=100.0,
        ),
        SolverCandidateEdge(
            match_id="m-24",
            fragment_a_id="f2",
            fragment_b_id="f4",
            score=0.81,
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[0.0, 100.0],
            anchor_a_xy=[50.0, 100.0],
            anchor_b_xy=[50.0, 0.0],
            seam_length_px=100.0,
        ),
    ]

    greedy_res = solve_global_layout(nodes, edges, config=SolverConfig(strategy="greedy", max_alternative_layouts=1))
    beam_res = solve_global_layout(nodes, edges, config=SolverConfig(strategy="auto", max_alternative_layouts=3))

    assert beam_res.best_layout_index == 0
    assert beam_res.diagnostics.placed_count == 4
    assert beam_res.diagnostics.cycle_contradictions == 0
    assert beam_res.diagnostics.mean_seam_residual_px < 1.0
    assert beam_res.alternatives[0].global_energy_score >= greedy_res.alternatives[0].global_energy_score
    assert "beam_dsu" in beam_res.diagnostics.strategy_used

    # Compact 2x2 beats wide decoy strip
    by_id = {p.fragment_id: p for p in beam_res.placements}
    dx_12 = abs(by_id["f2"].x - by_id["f1"].x)
    assert dx_12 < 120.0


def test_2opt_repair_relocates_suboptimal_leaf_node():
    """2-opt detaches a weakly-attached spiky leaf node and snaps it to a compact higher-score seam."""
    nodes = [
        SolverFragmentNode(fragment_id="f1", fragment_code="P01-F0001", width=100, height=100, area_px=10000.0),
        SolverFragmentNode(fragment_id="f2", fragment_code="P01-F0002", width=100, height=100, area_px=10000.0),
        SolverFragmentNode(fragment_id="f3", fragment_code="P01-F0003", width=100, height=100, area_px=10000.0),
    ]
    edges = [
        SolverCandidateEdge(
            match_id="m-12", fragment_a_id="f1", fragment_b_id="f2",
            score=0.90, relative_rotation_deg=0.0, translation_xy=[100.0, 0.0],
            anchor_a_xy=[100.0, 50.0], anchor_b_xy=[0.0, 50.0], seam_length_px=100.0,
        ),
        # Weak wrong edge making a skinny 300x100 strip
        SolverCandidateEdge(
            match_id="m-23-bad", fragment_a_id="f2", fragment_b_id="f3",
            score=0.55, relative_rotation_deg=0.0, translation_xy=[100.0, 0.0],
            anchor_a_xy=[100.0, 50.0], anchor_b_xy=[0.0, 50.0], seam_length_px=100.0,
        ),
        # Stronger compact edge putting f3 right below f1
        SolverCandidateEdge(
            match_id="m-13-good", fragment_a_id="f1", fragment_b_id="f3",
            score=0.78, relative_rotation_deg=0.0, translation_xy=[0.0, 100.0],
            anchor_a_xy=[50.0, 100.0], anchor_b_xy=[50.0, 0.0], seam_length_px=100.0,
        ),
    ]
    cfg = SolverConfig()
    graph = build_relationship_graph(nodes, edges, cfg)
    edge_by_id = {e.match_id: e for e in graph.edges}

    dsu = RigidDSU(nodes_map=graph.nodes)
    assert dsu.try_merge(edge_by_id["m-12"], cfg)[0]
    assert dsu.try_merge(edge_by_id["m-23-bad"], cfg)[0]

    repaired, changed = repair_dsu_with_2opt(dsu, graph, cfg)
    assert changed is True
    assert "m-13-good" in repaired.active_match_ids
    assert "m-23-bad" not in repaired.active_match_ids


def test_locked_anchors_never_move_under_beam_and_2opt():
    """Locked manual anchor coordinates stay exact across DSU merging, Beam Search, and 2-opt."""
    nodes, edges = _make_arbitrary_sheet(7, seed=17)
    anchor = LockedPlacementAnchor(fragment_id="p003", x=777.0, y=444.0, rotation=22.5, scale=1.0)

    res = solve_global_layout(nodes, edges, locked_anchors=[anchor], config=SolverConfig(strategy="auto"))
    assert res.diagnostics.locked_anchor_count == 1
    assert res.diagnostics.placed_count == 7

    by_id = {p.fragment_id: p for p in res.placements}
    assert by_id["p003"].x == 777.0
    assert by_id["p003"].y == 444.0
    assert by_id["p003"].rotation == 22.5
    assert by_id["p003"].is_locked is True


def test_large_n_auto_selects_kruskal_dsu_and_finishes_fast():
    """At N=80, auto strategy chooses fast kruskal_dsu with spatial checks and finishes well under budget."""
    cfg = SolverConfig(strategy="auto", max_solve_time_ms=4000)
    w, label, _ = choose_adaptive_strategy(80, cfg)
    assert w == 1
    assert label == "kruskal_dsu"

    nodes, edges = _make_arbitrary_sheet(80, seed=55)
    t0 = time.perf_counter()
    res = solve_global_layout(nodes, edges, config=cfg)
    elapsed_ms = (time.perf_counter() - t0) * 1000.0

    assert res.diagnostics.placed_count == 80
    assert res.diagnostics.unplaced_count == 0
    assert res.diagnostics.component_count == 1
    assert res.diagnostics.overlap_conflicts == 0
    assert elapsed_ms < 10000.0
