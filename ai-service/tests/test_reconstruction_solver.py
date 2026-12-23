"""Reproducible Phase 10 solver tests: 5-10 & 20-50 benchmarks, contradictions, locked anchors, API."""

from __future__ import annotations

import math

from fastapi.testclient import TestClient

from app.main import app
from app.reconstruction import (
    LockedPlacementAnchor,
    PageDimensionHint,
    SolverCandidateEdge,
    SolverConfig,
    SolverFragmentNode,
    solve_global_layout,
)
from app.reconstruction.transforms import (
    Pose2D,
    compose_pose,
    invert_pose,
    polygon_overlap_ratio,
    transform_point,
    world_shapely_polygon,
)


def _build_grid_dataset(
    rows: int,
    cols: int,
    tile_w: int = 100,
    tile_h: int = 100,
    rotations_deg: list[float] | None = None,
    include_noise_edges: bool = False,
    unlinked_count: int = 0,
) -> tuple[list[SolverFragmentNode], list[SolverCandidateEdge], dict[str, Pose2D]]:
    """Create synthetic ground-truth tiled fragments with realistic rotated pairwise transforms."""
    nodes: list[SolverFragmentNode] = []
    gt_poses: dict[str, Pose2D] = {}

    # Ground truth places tile(r, c) so its world bbox sits at [c*tile_w, (c+1)*tile_w] x [r*tile_h, (r+1)*tile_h]
    # even when fragment local frame is rotated by rot_deg.
    for r in range(rows):
        for c in range(cols):
            idx = r * cols + c
            fid = f"frag-{idx:02d}"
            rot = rotations_deg[idx % len(rotations_deg)] if rotations_deg else 0.0
            # Local tile has top-left at (0,0), bottom-right at (tile_w, tile_h).
            # Place local center at world tile center after rotation around (tile_w/2, tile_h/2).
            cx_world = c * tile_w + tile_w * 0.5
            cy_world = r * tile_h + tile_h * 0.5
            rad = math.radians(rot)
            rx = math.cos(rad) * (tile_w * 0.5) - math.sin(rad) * (tile_h * 0.5)
            ry = math.sin(rad) * (tile_w * 0.5) + math.cos(rad) * (tile_h * 0.5)
            gt_poses[fid] = Pose2D(x=cx_world - rx, y=cy_world - ry, rotation_deg=rot, scale=1.0)
            nodes.append(
                SolverFragmentNode(
                    fragment_id=fid,
                    fragment_code=f"P01-F{idx + 1:04d}",
                    width=tile_w,
                    height=tile_h,
                    area_px=float(tile_w * tile_h),
                    boundary_polygon=[[0.0, 0.0], [float(tile_w), 0.0], [float(tile_w), float(tile_h)], [0.0, float(tile_h)]],
                )
            )

    edges: list[SolverCandidateEdge] = []
    edge_idx = 0

    def add_true_edge(a_id: str, b_id: str, world_mid: tuple[float, float], seam_len: float, score: float) -> None:
        nonlocal edge_idx
        edge_idx += 1
        pa = gt_poses[a_id]
        pb = gt_poses[b_id]
        rel = compose_pose(invert_pose(pa), pb)
        anchor_a = transform_point(invert_pose(pa), world_mid)
        anchor_b = transform_point(invert_pose(pb), world_mid)
        edges.append(
            SolverCandidateEdge(
                match_id=f"m-{edge_idx:03d}",
                fragment_a_id=a_id,
                fragment_b_id=b_id,
                score=score,
                status="proposed",
                confidence_tier="high" if score >= 0.8 else "medium",
                relative_rotation_deg=round(rel.rotation_deg, 3),
                translation_xy=[round(rel.x, 3), round(rel.y, 3)],
                anchor_a_xy=[round(anchor_a[0], 3), round(anchor_a[1], 3)],
                anchor_b_xy=[round(anchor_b[0], 3), round(anchor_b[1], 3)],
                seam_length_px=seam_len,
                overlap_penalty_ratio=0.0,
            )
        )

    for r in range(rows):
        for c in range(cols):
            a_id = f"frag-{r * cols + c:02d}"
            if c + 1 < cols:
                b_id = f"frag-{r * cols + (c + 1):02d}"
                world_mid = ((c + 1) * float(tile_w), r * float(tile_h) + tile_h * 0.5)
                add_true_edge(a_id, b_id, world_mid, float(tile_h), 0.90 - 0.01 * ((r + c) % 4))
            if r + 1 < rows:
                b_id = f"frag-{(r + 1) * cols + c:02d}"
                world_mid = (c * float(tile_w) + tile_w * 0.5, (r + 1) * float(tile_h))
                add_true_edge(a_id, b_id, world_mid, float(tile_w), 0.86 - 0.01 * ((r * 2 + c) % 4))

    if include_noise_edges and rows * cols >= 4:
        # Inject discordant cycle edge between opposite corners (frag-00 -> frag-last)
        edge_idx += 1
        edges.append(
            SolverCandidateEdge(
                match_id=f"m-conflict-{edge_idx}",
                fragment_a_id="frag-00",
                fragment_b_id=f"frag-{rows * cols - 1:02d}",
                score=0.58,
                status="proposed",
                confidence_tier="uncertain",
                relative_rotation_deg=17.0,
                translation_xy=[42.0, 15.0],
                anchor_a_xy=[float(tile_w), tile_h * 0.5],
                anchor_b_xy=[0.0, tile_h * 0.5],
                seam_length_px=float(tile_h),
                overlap_penalty_ratio=0.02,
            )
        )

    for u in range(unlinked_count):
        uid = f"frag-uncertain-{u:02d}"
        nodes.append(
            SolverFragmentNode(
                fragment_id=uid,
                fragment_code=f"P01-U{u + 1:03d}",
                width=tile_w,
                height=tile_h,
                area_px=float(tile_w * tile_h),
            )
        )
        # Weak/overlapping noise candidate only (< min_edge_score or rejected)
        edges.append(
            SolverCandidateEdge(
                match_id=f"m-weak-{u:02d}",
                fragment_a_id="frag-00",
                fragment_b_id=uid,
                score=0.14,
                status="proposed",
                confidence_tier="uncertain",
                relative_rotation_deg=0.0,
                translation_xy=[10.0, 10.0],
                anchor_a_xy=[float(tile_w), tile_h * 0.5],
                anchor_b_xy=[0.0, tile_h * 0.5],
                seam_length_px=float(tile_h),
                overlap_penalty_ratio=0.0,
            )
        )

    return nodes, edges, gt_poses


def test_controlled_six_fragment_deterministic_reconstruction():
    """Verify 5-10 piece (2x3 = 6 rotated pieces) solves deterministically with near-zero overlap and seam gap."""
    nodes, edges, _ = _build_grid_dataset(
        rows=2, cols=3, rotations_deg=[0.0, 90.0, -90.0, 180.0, 0.0, 90.0]
    )

    res1 = solve_global_layout(nodes, edges, page_hint=PageDimensionHint(page_size="A4"))
    res2 = solve_global_layout(nodes, edges, page_hint=PageDimensionHint(page_size="A4"))

    assert res1.diagnostics.placed_count == 6
    assert res1.diagnostics.unplaced_count == 0
    assert res1.diagnostics.component_count == 1
    assert res1.diagnostics.mean_seam_residual_px < 1.5
    assert res1.diagnostics.cycle_contradictions == 0
    assert res1.canvas_bounds.inferred_from_page_settings is True
    assert res1.canvas_bounds.target_page_width == 2480

    # Deterministic exact repeatability
    assert [(p.fragment_id, p.x, p.y, p.rotation) for p in res1.placements] == [
        (p.fragment_id, p.x, p.y, p.rotation) for p in res2.placements
    ]

    # Verify zero non-trivial overlaps among final placed fragments
    node_map = {n.fragment_id: n for n in nodes}
    polys = [world_shapely_polygon(node_map[p.fragment_id], Pose2D(p.x, p.y, p.rotation, p.scale)) for p in res1.placements]
    for i in range(len(polys)):
        for j in range(i + 1, len(polys)):
            assert polygon_overlap_ratio(polys[i], polys[j]) <= 0.02


def test_controlled_twenty_five_fragment_benchmark_with_contradictions_and_unplaced():
    """Verify 20-50 piece (25 valid + 2 uncertain + discordant cycle) benchmark leaves uncertain fragments unplaced."""
    nodes, edges, _ = _build_grid_dataset(
        rows=5,
        cols=5,
        rotations_deg=[0.0, 90.0, 180.0, -90.0],
        include_noise_edges=True,
        unlinked_count=2,
    )

    result = solve_global_layout(nodes, edges, config=SolverConfig(max_alternative_layouts=3))

    assert result.diagnostics.nodes_total == 27
    assert result.diagnostics.placed_count == 25
    assert result.diagnostics.unplaced_count == 2
    assert {u.fragment_id for u in result.unplaced_fragments} == {"frag-uncertain-00", "frag-uncertain-01"}
    assert result.diagnostics.cycle_contradictions >= 1
    assert result.diagnostics.mean_seam_residual_px < 2.0
    assert result.diagnostics.global_consistency_score >= 0.75
    assert len(result.alternatives) >= 2


def test_overlap_contradiction_and_locked_manual_anchor_preservation():
    """Verify overlap conflicts keep bad fragment unplaced and locked manual anchors remain pinned."""
    nodes = [
        SolverFragmentNode(fragment_id="f1", fragment_code="P01-F0001", width=100, height=100, area_px=10000),
        SolverFragmentNode(fragment_id="f2", fragment_code="P01-F0002", width=100, height=100, area_px=10000),
        SolverFragmentNode(fragment_id="f3", fragment_code="P01-F0003", width=100, height=100, area_px=10000),
    ]
    edges = [
        # Valid join: f2 touches right side of f1 cleanly at x=100
        SolverCandidateEdge(
            match_id="m-good",
            fragment_a_id="f1",
            fragment_b_id="f2",
            score=0.91,
            status="accepted",
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[100.0, 0.0],
            anchor_a_xy=[100.0, 50.0],
            anchor_b_xy=[0.0, 50.0],
            seam_length_px=100.0,
            overlap_penalty_ratio=0.0,
        ),
        # Contradictory join: claims f3 goes right back on top of f1 ([0,0]!)
        SolverCandidateEdge(
            match_id="m-overlap-bad",
            fragment_a_id="f2",
            fragment_b_id="f3",
            score=0.62,
            status="proposed",
            confidence_tier="medium",
            relative_rotation_deg=0.0,
            translation_xy=[-95.0, 0.0],
            anchor_a_xy=[0.0, 50.0],
            anchor_b_xy=[95.0, 50.0],
            seam_length_px=100.0,
            overlap_penalty_ratio=0.0,
        ),
    ]

    anchor = LockedPlacementAnchor(fragment_id="f1", x=520.0, y=310.0, rotation=15.0, scale=1.0)
    result = solve_global_layout(nodes, edges, locked_anchors=[anchor])

    assert result.diagnostics.locked_anchor_count == 1
    assert result.diagnostics.overlap_conflicts == 1
    assert result.diagnostics.placed_count == 2
    assert result.diagnostics.unplaced_count == 1
    assert result.unplaced_fragments[0].fragment_id == "f3"
    assert result.unplaced_fragments[0].reason == "overlap_contradiction"

    by_id = {p.fragment_id: p for p in result.placements}
    assert by_id["f1"].x == 520.0
    assert by_id["f1"].y == 310.0
    assert by_id["f1"].rotation == 15.0
    assert by_id["f1"].is_locked is True
    assert by_id["f1"].placement_source == "manual"
    assert by_id["f2"].is_locked is False
    assert by_id["f2"].placement_source == "automatic"


def test_reconstruction_solve_http_endpoint():
    """Verify POST /api/v1/reconstruction/solve API serialization and response fields."""
    nodes, edges, _ = _build_grid_dataset(rows=2, cols=2, rotations_deg=[0.0, 0.0, 90.0, 0.0])
    client = TestClient(app)

    resp = client.post(
        "/api/v1/reconstruction/solve",
        json={
            "fragments": [n.model_dump() for n in nodes],
            "edges": [e.model_dump() for e in edges],
            "page_hint": {"page_size": "Custom", "width": 1200, "height": 900},
        },
    )
    assert resp.status_code == 200
    body = resp.json()
    assert body["diagnostics"]["placed_count"] == 4
    assert body["canvas_bounds"]["target_page_width"] == 1200
    assert len(body["placements"]) == 4


def test_defer_ambiguous_outer_bridges_separates_strong_clusters():
    """With defer_ambiguous_outer_bridges=True, an ambiguous outer-margin bridge splits two strong torn clusters."""
    nodes = [
        SolverFragmentNode(fragment_id=f"f{i}", fragment_code=f"P01-F000{i}", width=100, height=100, area_px=10000.0)
        for i in range(1, 5)
    ]
    edges = [
        SolverCandidateEdge(
            match_id="m-top", fragment_a_id="f1", fragment_b_id="f2",
            score=0.90, confidence_tier="high", relative_rotation_deg=0.0,
            translation_xy=[100.0, 0.0], anchor_a_xy=[100.0, 50.0], anchor_b_xy=[0.0, 50.0],
        ),
        SolverCandidateEdge(
            match_id="m-bot", fragment_a_id="f3", fragment_b_id="f4",
            score=0.88, confidence_tier="high", relative_rotation_deg=0.0,
            translation_xy=[100.0, 0.0], anchor_a_xy=[100.0, 50.0], anchor_b_xy=[0.0, 50.0],
        ),
        SolverCandidateEdge(
            match_id="m-outer-bridge", fragment_a_id="f2", fragment_b_id="f3",
            score=0.72, confidence_tier="medium", relative_rotation_deg=0.0,
            translation_xy=[100.0, 0.0], anchor_a_xy=[100.0, 50.0], anchor_b_xy=[0.0, 50.0],
            is_ambiguous_outer=True,
        ),
    ]

    merged = solve_global_layout(nodes, edges, config=SolverConfig(defer_ambiguous_outer_bridges=False))
    split = solve_global_layout(nodes, edges, config=SolverConfig(defer_ambiguous_outer_bridges=True))

    assert merged.diagnostics.placed_count == 4
    assert merged.diagnostics.component_count == 1
    assert split.diagnostics.placed_count == 4
    assert split.diagnostics.component_count == 2
