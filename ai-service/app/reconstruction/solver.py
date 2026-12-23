"""Deterministic Phase 10 global reconstruction solver and diagnostics engine."""

from __future__ import annotations

import heapq
import math
import time
from dataclasses import dataclass

from shapely.geometry import Polygon

from app.reconstruction.beam_search import run_adaptive_beam_search
from app.reconstruction.dsu import RigidDSU
from app.reconstruction.graph import GraphEdge, RelationshipGraph, build_relationship_graph
from app.reconstruction.layout_score import score_layout_state
from app.reconstruction.local_refine import repair_dsu_with_2opt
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
from app.reconstruction.transforms import (
    Pose2D,
    angle_diff_deg,
    compose_pose,
    polygon_overlap_ratio,
    transform_point,
    world_shapely_polygon,
    wrap_angle_deg,
)

_PAGE_SIZE_PRESETS_PX: dict[str, tuple[int, int]] = {
    "A4": (2480, 3508),
    "A5": (1748, 2480),
    "LETTER": (2550, 3300),
    "LEGAL": (2550, 4200),
}


@dataclass
class _SolveRunOutput:
    placements: list[PlacedFragmentPose]
    unplaced: list[UnplacedFragmentInfo]
    components: list[ConnectedComponentGroup]
    contradictions: list[ContradictionRecord]
    canvas_bounds: CanvasBounds
    diagnostics: SolverDiagnostics
    used_match_ids: list[str]
    ambiguous_match_ids: list[str]
    global_score: float
    energy_score: float = 0.0
    strategy_label: str = "greedy"


def _resolve_target_page_dims(page_hint: PageDimensionHint | None) -> tuple[int | None, int | None]:
    if page_hint is None:
        return None, None
    if page_hint.width and page_hint.height:
        return int(page_hint.width), int(page_hint.height)
    if page_hint.page_size:
        key = page_hint.page_size.strip().upper()
        if key in _PAGE_SIZE_PRESETS_PX:
            return _PAGE_SIZE_PRESETS_PX[key]
    return None, None


def _compute_seam_residual(pose_a: Pose2D, pose_b: Pose2D, edge: GraphEdge) -> tuple[float, float]:
    """Return (translation_gap_px, rotation_error_deg) for edge connecting placed poses A and B."""
    ga = transform_point(pose_a, edge.anchor_a_xy)
    gb = transform_point(pose_b, edge.anchor_b_xy)
    gap_px = math.hypot(ga[0] - gb[0], ga[1] - gb[1])
    rot_diff = abs(angle_diff_deg(pose_b.rotation_deg - pose_a.rotation_deg, edge.relative_rotation_deg))
    return gap_px, rot_diff


class _SpatialPolyGrid:
    """2D cell spatial hash avoiding O(N^2) polygon overlap checks during 200-1000+ fragment placement."""

    def __init__(self, cell_size: float = 160.0) -> None:
        self.cell_size = max(40.0, cell_size)
        self._cells: dict[tuple[int, int], set[str]] = {}
        self._items: dict[str, tuple[tuple[float, float, float, float], Polygon]] = {}

    def _cell_range(self, bounds: tuple[float, float, float, float]) -> tuple[int, int, int, int]:
        inv = 1.0 / self.cell_size
        return (
            int(math.floor(bounds[0] * inv)),
            int(math.floor(bounds[1] * inv)),
            int(math.floor(bounds[2] * inv)),
            int(math.floor(bounds[3] * inv)),
        )

    def add(self, fid: str, poly: Polygon | None) -> None:
        if poly is None:
            return
        b = poly.bounds
        if not b:
            return
        bounds = (float(b[0]), float(b[1]), float(b[2]), float(b[3]))
        self.remove(fid)
        self._items[fid] = (bounds, poly)
        gx0, gy0, gx1, gy1 = self._cell_range(bounds)
        for gx in range(gx0, gx1 + 1):
            for gy in range(gy0, gy1 + 1):
                self._cells.setdefault((gx, gy), set()).add(fid)

    def remove(self, fid: str) -> None:
        old = self._items.pop(fid, None)
        if old is None:
            return
        gx0, gy0, gx1, gy1 = self._cell_range(old[0])
        for gx in range(gx0, gx1 + 1):
            for gy in range(gy0, gy1 + 1):
                bucket = self._cells.get((gx, gy))
                if bucket is not None:
                    bucket.discard(fid)

    def max_overlap(self, candidate_id: str, candidate_poly: Polygon | None) -> tuple[float, str | None]:
        if candidate_poly is None:
            return 0.0, None
        cb = candidate_poly.bounds
        if not cb:
            return 0.0, None
        cx0, cy0, cx1, cy1 = float(cb[0]), float(cb[1]), float(cb[2]), float(cb[3])
        gx0, gy0, gx1, gy1 = self._cell_range((cx0, cy0, cx1, cy1))
        checked: set[str] = set()
        worst = 0.0
        worst_other: str | None = None
        for gx in range(gx0, gx1 + 1):
            for gy in range(gy0, gy1 + 1):
                bucket = self._cells.get((gx, gy))
                if not bucket:
                    continue
                for other_id in bucket:
                    if other_id == candidate_id or other_id in checked:
                        continue
                    checked.add(other_id)
                    ob, other_poly = self._items[other_id]
                    if cx1 <= ob[0] or ob[2] <= cx0 or cy1 <= ob[1] or ob[3] <= cy0:
                        continue
                    ratio = polygon_overlap_ratio(candidate_poly, other_poly)
                    if ratio > worst:
                        worst = ratio
                        worst_other = other_id
        return worst, worst_other


def _max_overlap_with_existing(
    candidate_id: str,
    candidate_poly: Polygon | None,
    placed_polys: dict[str, Polygon | None],
    spatial_grid: _SpatialPolyGrid | None = None,
) -> tuple[float, str | None]:
    """Find highest overlap ratio using spatial index when supplied, else O(N) scan."""
    if spatial_grid is not None:
        return spatial_grid.max_overlap(candidate_id, candidate_poly)
    if candidate_poly is None:
        return 0.0, None
    cand_bounds = candidate_poly.bounds
    if not cand_bounds:
        return 0.0, None
    cx0, cy0, cx1, cy1 = cand_bounds
    worst = 0.0
    worst_other: str | None = None
    for other_id, other_poly in placed_polys.items():
        if other_id == candidate_id or other_poly is None:
            continue
        ob = other_poly.bounds
        if not ob or cx1 <= ob[0] or ob[2] <= cx0 or cy1 <= ob[1] or ob[3] <= cy0:
            continue
        ratio = polygon_overlap_ratio(candidate_poly, other_poly)
        if ratio > worst:
            worst = ratio
            worst_other = other_id
    return worst, worst_other


def _refine_component_poses(
    component_nodes: list[str],
    component_edges: list[GraphEdge],
    poses: dict[str, Pose2D],
    locked_ids: set[str],
    nodes_map: dict[str, SolverFragmentNode],
    all_placed_polys: dict[str, Polygon | None],
    config: SolverConfig,
    spatial_grid: _SpatialPolyGrid | None = None,
) -> None:
    """Run damped Gauss-Seidel relaxation over loop-closing edges while preserving locked anchors."""
    if config.refine_iterations <= 0 or len(component_nodes) < 2 or not component_edges:
        return

    # Only components with cycles (E > V - 1) gain constraint refinement beyond spanning tree poses.
    if len(component_edges) <= len(component_nodes) - 1:
        return

    incident: dict[str, list[GraphEdge]] = {nid: [] for nid in component_nodes}
    for edge in component_edges:
        if edge.a_id in incident and edge.b_id in incident:
            incident[edge.a_id].append(edge)
            incident[edge.b_id].append(edge)

    def mean_residual(candidate_poses: dict[str, Pose2D]) -> float:
        if not component_edges:
            return 0.0
        return sum(_compute_seam_residual(candidate_poses[e.a_id], candidate_poses[e.b_id], e)[0] for e in component_edges) / len(
            component_edges
        )

    baseline_poses = {nid: poses[nid] for nid in component_nodes}
    baseline_residual = mean_residual(baseline_poses)
    working = dict(baseline_poses)

    alpha = 0.45
    for _ in range(config.refine_iterations):
        for nid in component_nodes:
            if nid in locked_ids:
                continue
            edges_for_node = incident.get(nid, [])
            if not edges_for_node:
                continue

            sum_w = 0.0
            sum_x = 0.0
            sum_y = 0.0
            sum_cos = 0.0
            sum_sin = 0.0
            for edge in edges_for_node:
                other_id = edge.b_id if edge.a_id == nid else edge.a_id
                rel = edge.pose_b_from_a if edge.a_id == nid else edge.pose_a_from_b
                pred = compose_pose(working[other_id], rel)
                w = max(0.1, edge.priority)
                sum_w += w
                sum_x += w * pred.x
                sum_y += w * pred.y
                rad = math.radians(pred.rotation_deg)
                sum_cos += w * math.cos(rad)
                sum_sin += w * math.sin(rad)

            if sum_w <= 1e-9:
                continue
            target_x = sum_x / sum_w
            target_y = sum_y / sum_w
            target_rot = math.degrees(math.atan2(sum_sin, sum_cos))
            old = working[nid]
            damped_rot = wrap_angle_deg(old.rotation_deg + alpha * angle_diff_deg(target_rot, old.rotation_deg))
            working[nid] = Pose2D(
                x=old.x + alpha * (target_x - old.x),
                y=old.y + alpha * (target_y - old.y),
                rotation_deg=damped_rot,
                scale=old.scale,
            )

    new_residual = mean_residual(working)
    if new_residual > baseline_residual + 1e-4:
        return

    # Verify refinement does not introduce invalid overlaps in O(N) via spatial hash grid.
    temp_map: dict[str, Polygon | None] = {}
    cell_sz = spatial_grid.cell_size if spatial_grid is not None else 160.0
    local_grid = _SpatialPolyGrid(cell_size=cell_sz)
    for nid in component_nodes:
        p_new = world_shapely_polygon(nodes_map[nid], working[nid])
        temp_map[nid] = p_new
        local_grid.add(nid, p_new)

    comp_set = set(component_nodes)
    for nid in component_nodes:
        cand_p = temp_map[nid]
        if cand_p is None:
            continue
        worst_local, _ = local_grid.max_overlap(nid, cand_p)
        if worst_local > config.max_placement_overlap_ratio:
            return
        if len(all_placed_polys) > len(component_nodes):
            worst_ext, ext_other = _max_overlap_with_existing(
                nid, cand_p, all_placed_polys, spatial_grid=spatial_grid
            )
            if worst_ext > config.max_placement_overlap_ratio and ext_other not in comp_set:
                return

    for nid in component_nodes:
        poses[nid] = working[nid]
        all_placed_polys[nid] = temp_map[nid]
        if spatial_grid is not None:
            spatial_grid.add(nid, temp_map[nid])


def _pack_disconnected_components(
    components_nodes: dict[str, list[str]],
    poses: dict[str, Pose2D],
    locked_ids: set[str],
    nodes_map: dict[str, SolverFragmentNode],
    polys: dict[str, Polygon | None],
    page_hint: PageDimensionHint | None,
    config: SolverConfig,
) -> CanvasBounds:
    """Shift unlocked disconnected components cleanly into non-overlapping canvas bounds."""
    target_w, target_h = _resolve_target_page_dims(page_hint)

    def component_bbox(nids: list[str]) -> tuple[float, float, float, float]:
        xs: list[float] = []
        ys: list[float] = []
        for nid in nids:
            poly = polys.get(nid)
            if poly is not None:
                bx0, by0, bx1, by1 = poly.bounds
                xs.extend([bx0, bx1])
                ys.extend([by0, by1])
            else:
                p = poses[nid]
                n = nodes_map[nid]
                xs.extend([p.x, p.x + n.width])
                ys.extend([p.y, p.y + n.height])
        return min(xs), min(ys), max(xs), max(ys)

    locked_comp_ids: list[str] = []
    unlocked_comp_ids: list[str] = []
    for cid, nids in sorted(components_nodes.items()):
        if any(nid in locked_ids for nid in nids):
            locked_comp_ids.append(cid)
        else:
            unlocked_comp_ids.append(cid)

    cursor_x = config.canvas_margin_px
    cursor_y = config.canvas_margin_px
    row_max_h = 0.0
    max_row_w = float(target_w) if target_w else 2400.0

    if locked_comp_ids:
        locked_nodes = [nid for cid in locked_comp_ids for nid in components_nodes[cid]]
        _, ly0, lx1, _ = component_bbox(locked_nodes)
        cursor_x = lx1 + config.component_gap_px
        cursor_y = max(config.canvas_margin_px, ly0)

    for cid in unlocked_comp_ids:
        nids = components_nodes[cid]
        x0, y0, x1, y1 = component_bbox(nids)
        cw, ch = x1 - x0, y1 - y0
        if cursor_x > config.canvas_margin_px and (cursor_x + cw) > max_row_w:
            cursor_x = config.canvas_margin_px
            cursor_y += row_max_h + config.component_gap_px
            row_max_h = 0.0

        dx = cursor_x - x0
        dy = cursor_y - y0
        if abs(dx) > 1e-6 or abs(dy) > 1e-6:
            for nid in nids:
                old = poses[nid]
                poses[nid] = Pose2D(x=old.x + dx, y=old.y + dy, rotation_deg=old.rotation_deg, scale=old.scale)
                polys[nid] = world_shapely_polygon(nodes_map[nid], poses[nid])

        cursor_x += cw + config.component_gap_px
        row_max_h = max(row_max_h, ch)

    all_placed = [nid for nids in components_nodes.values() for nid in nids]
    if not all_placed:
        w = float(target_w) if target_w else 0.0
        h = float(target_h) if target_h else 0.0
        return CanvasBounds(
            min_x=0.0,
            min_y=0.0,
            max_x=w,
            max_y=h,
            width=w,
            height=h,
            inferred_from_page_settings=target_w is not None,
            target_page_width=target_w,
            target_page_height=target_h,
            exceeds_page_bounds=False,
        )

    fx0, fy0, fx1, fy1 = component_bbox(all_placed)
    min_x = round(min(0.0, fx0) if locked_comp_ids else max(0.0, fx0 - config.canvas_margin_px), 2)
    min_y = round(min(0.0, fy0) if locked_comp_ids else max(0.0, fy0 - config.canvas_margin_px), 2)
    content_w = round((fx1 - min_x) + config.canvas_margin_px, 2)
    content_h = round((fy1 - min_y) + config.canvas_margin_px, 2)
    exceeds = bool(target_w and target_h and (content_w > target_w or content_h > target_h))
    final_w = float(max(content_w, float(target_w))) if target_w else content_w
    final_h = float(max(content_h, float(target_h))) if target_h else content_h

    return CanvasBounds(
        min_x=min_x,
        min_y=min_y,
        max_x=round(min_x + final_w, 2),
        max_y=round(min_y + final_h, 2),
        width=round(final_w, 2),
        height=round(final_h, 2),
        inferred_from_page_settings=target_w is not None,
        target_page_width=target_w,
        target_page_height=target_h,
        exceeds_page_bounds=exceeds,
    )


def _execute_single_solve(
    graph: RelationshipGraph,
    locked_anchors: list[LockedPlacementAnchor],
    page_hint: PageDimensionHint | None,
    config: SolverConfig,
    promote_isolated_to_components: bool = False,
) -> _SolveRunOutput:
    """Run one deterministic graph-propagation + refinement solve pass."""
    placed_poses: dict[str, Pose2D] = {}
    placed_polys: dict[str, Polygon | None] = {}
    max_dim = max((max(n.width, n.height) for n in graph.nodes.values()), default=120.0)
    spatial_grid = _SpatialPolyGrid(cell_size=max(80.0, float(max_dim) * 1.4))
    placed_comp: dict[str, str] = {}
    locked_ids: set[str] = set()
    active_edges: list[GraphEdge] = []
    seen_match_ids: set[str] = set()
    contradictions: list[ContradictionRecord] = []
    node_review_reasons: dict[str, list[str]] = {nid: [] for nid in graph.nodes}
    node_confidence: dict[str, float] = {}
    rejected_for_overlap_ids: set[str] = set()
    unplaced_reasons: dict[str, str] = {}
    used_anchors: dict[str, list[tuple[float, float]]] = {}

    comp_counter = 0

    def is_anchor_occupied(nid: str, anchor: tuple[float, float], seam_len: float) -> bool:
        min_sep = min(40.0, max(8.0, 0.25 * seam_len))
        for ux, uy in used_anchors.get(nid, []):
            if math.hypot(ux - anchor[0], uy - anchor[1]) <= min_sep:
                return True
        return False

    def record_edge_anchors(edge: GraphEdge) -> None:
        used_anchors.setdefault(edge.a_id, []).append(edge.anchor_a_xy)
        used_anchors.setdefault(edge.b_id, []).append(edge.anchor_b_xy)

    def next_comp_id() -> str:
        nonlocal comp_counter
        comp_counter += 1
        return f"C{comp_counter:02d}"

    def propagate_from_queue(heap: list[tuple[float, str, str, GraphEdge]]) -> None:
        while heap:
            _, _, src_id, edge = heapq.heappop(heap)
            step = edge.directed_from(src_id)
            dst_id = step.dst_id

            if dst_id in placed_poses:
                # Cycle check if edge connects two placed fragments and has not yet been checked.
                if edge.match_id in seen_match_ids:
                    continue
                seen_match_ids.add(edge.match_id)
                pose_a = placed_poses[edge.a_id]
                pose_b = placed_poses[edge.b_id]
                gap_px, rot_err = _compute_seam_residual(pose_a, pose_b, edge)

                if (
                    gap_px > config.max_cycle_translation_error_px
                    or rot_err > config.max_cycle_rotation_error_deg
                    or placed_comp[edge.a_id] != placed_comp[edge.b_id]
                ):
                    both_locked = edge.a_id in locked_ids and edge.b_id in locked_ids
                    kind = "locked_anchor_conflict" if both_locked else "cycle_closure_mismatch"
                    contradictions.append(
                        ContradictionRecord(
                            kind=kind,
                            severity="error" if edge.status == "accepted" else "warning",
                            fragment_ids=[edge.a_id, edge.b_id],
                            match_ids=[edge.match_id],
                            translation_error_px=round(gap_px, 2),
                            rotation_error_deg=round(rot_err, 2),
                            overlap_ratio=None,
                            resolution_action="ignored_conflicting_cycle_edge",
                            details=(
                                f"Cycle closure exceeded tolerance ({gap_px:.1f}px gap, {rot_err:.1f} deg rot) "
                                f"on edge {edge.match_id}; preserved higher-confidence placements."
                            ),
                        )
                    )
                    node_review_reasons[edge.a_id].append(f"{kind}:{edge.match_id}")
                    node_review_reasons[edge.b_id].append(f"{kind}:{edge.match_id}")
                else:
                    active_edges.append(edge)
                continue

            # Attempt to attach unplaced dst_id onto placed src_id.
            if edge.score < config.min_edge_score and edge.status != "accepted":
                continue

            seen_match_ids.add(edge.match_id)
            cand_pose = compose_pose(placed_poses[src_id], step.rel_pose)
            cand_poly = world_shapely_polygon(graph.nodes[dst_id], cand_pose)
            worst_overlap, worst_other = _max_overlap_with_existing(
                dst_id, cand_poly, placed_polys, spatial_grid=spatial_grid
            )

            if worst_overlap > config.max_placement_overlap_ratio:
                contradictions.append(
                    ContradictionRecord(
                        kind="overlap_conflict",
                        severity="warning",
                        fragment_ids=[src_id, dst_id] + ([worst_other] if worst_other and worst_other != src_id else []),
                        match_ids=[edge.match_id],
                        translation_error_px=None,
                        rotation_error_deg=None,
                        overlap_ratio=round(worst_overlap, 4),
                        resolution_action="left_fragment_unplaced",
                        details=(
                            f"Placing fragment {graph.nodes[dst_id].fragment_code} via edge {edge.match_id} "
                            f"caused {worst_overlap:.2%} polygon overlap; kept unplaced."
                        ),
                    )
                )
                rejected_for_overlap_ids.add(dst_id)
                unplaced_reasons.setdefault(dst_id, "overlap_contradiction")
                node_review_reasons[src_id].append(f"overlap_conflict:{edge.match_id}")
                continue

            src_anchor = edge.anchor_a_xy if src_id == edge.a_id else edge.anchor_b_xy
            if is_anchor_occupied(src_id, src_anchor, edge.seam_length_px):
                continue

            # Check if dst has other high-confidence competing edges pointing elsewhere for review transparency
            other_strong = [
                e for e in graph.adjacency[dst_id] if e.match_id != edge.match_id and abs(e.score - edge.score) <= 0.12
            ]
            if other_strong and edge.status != "accepted":
                node_review_reasons[dst_id].append("close_alternative_join_exists")

            if edge.score < 0.65 and edge.status != "accepted":
                node_review_reasons[dst_id].append(f"low_join_confidence:{edge.score:.2f}")

            placed_poses[dst_id] = cand_pose
            placed_polys[dst_id] = cand_poly
            spatial_grid.add(dst_id, cand_poly)
            placed_comp[dst_id] = placed_comp[src_id]
            node_confidence[dst_id] = max(node_confidence.get(dst_id, 0.0), edge.score)
            active_edges.append(edge)
            record_edge_anchors(edge)
            rejected_for_overlap_ids.discard(dst_id)
            unplaced_reasons.pop(dst_id, None)

            for next_edge in graph.adjacency[dst_id]:
                if next_edge.match_id not in seen_match_ids:
                    heapq.heappush(heap, (-next_edge.priority, next_edge.match_id, dst_id, next_edge))

    # Stage 1: Commit locked/manual anchors first without altering their pose.
    for anchor in locked_anchors:
        if anchor.fragment_id not in graph.nodes or anchor.fragment_id in placed_poses:
            continue
        pose = Pose2D(
            x=float(anchor.x),
            y=float(anchor.y),
            rotation_deg=wrap_angle_deg(float(anchor.rotation)),
            scale=float(anchor.scale),
        )
        poly = world_shapely_polygon(graph.nodes[anchor.fragment_id], pose)
        worst_overlap, worst_other = _max_overlap_with_existing(
            anchor.fragment_id, poly, placed_polys, spatial_grid=spatial_grid
        )
        if worst_overlap > config.max_placement_overlap_ratio and worst_other:
            contradictions.append(
                ContradictionRecord(
                    kind="locked_anchor_conflict",
                    severity="error",
                    fragment_ids=[anchor.fragment_id, worst_other],
                    match_ids=[],
                    overlap_ratio=round(worst_overlap, 4),
                    resolution_action="respected_locked_anchors_with_warning",
                    details=(
                        f"Locked anchor {graph.nodes[anchor.fragment_id].fragment_code} overlaps "
                        f"{graph.nodes[worst_other].fragment_code} ({worst_overlap:.2%})."
                    ),
                )
            )
            node_review_reasons[anchor.fragment_id].append("locked_anchor_overlap")

        cid = next_comp_id()
        placed_poses[anchor.fragment_id] = pose
        placed_polys[anchor.fragment_id] = poly
        spatial_grid.add(anchor.fragment_id, poly)
        placed_comp[anchor.fragment_id] = cid
        locked_ids.add(anchor.fragment_id)
        node_confidence[anchor.fragment_id] = 1.0

    if locked_ids:
        anchor_heap: list[tuple[float, str, str, GraphEdge]] = []
        for lid in sorted(locked_ids):
            for edge in graph.adjacency[lid]:
                heapq.heappush(anchor_heap, (-edge.priority, edge.match_id, lid, edge))
        propagate_from_queue(anchor_heap)

    # Stage 2: Seed unlocked connected components from highest-confidence compatible candidate joins.
    for seed_edge in graph.edges:
        if seed_edge.match_id in seen_match_ids:
            continue
        a_id, b_id = seed_edge.a_id, seed_edge.b_id
        if a_id in placed_poses and b_id in placed_poses:
            # Verify inter-component or intra-component cycle compatibility.
            if seed_edge.match_id not in seen_match_ids:
                seen_match_ids.add(seed_edge.match_id)
                gap_px, rot_err = _compute_seam_residual(placed_poses[a_id], placed_poses[b_id], seed_edge)
                if (
                    gap_px <= config.max_cycle_translation_error_px
                    and rot_err <= config.max_cycle_rotation_error_deg
                    and placed_comp[a_id] == placed_comp[b_id]
                ):
                    active_edges.append(seed_edge)
                else:
                    contradictions.append(
                        ContradictionRecord(
                            kind="cycle_closure_mismatch",
                            severity="warning",
                            fragment_ids=[a_id, b_id],
                            match_ids=[seed_edge.match_id],
                            translation_error_px=round(gap_px, 2),
                            rotation_error_deg=round(rot_err, 2),
                            resolution_action="ignored_conflicting_cycle_edge",
                            details=(
                                f"Cross-edge {seed_edge.match_id} disagreed with existing placement "
                                f"({gap_px:.1f}px gap, {rot_err:.1f} deg rot)."
                            ),
                        )
                    )
            continue

        if a_id in placed_poses or b_id in placed_poses:
            # One endpoint already placed cleanly; propagate from that placed node.
            placed_end = a_id if a_id in placed_poses else b_id
            sub_heap: list[tuple[float, str, str, GraphEdge]] = [(-seed_edge.priority, seed_edge.match_id, placed_end, seed_edge)]
            propagate_from_queue(sub_heap)
            continue

        # Neither endpoint placed yet: check whether this qualifies as a reliable component seed.
        if seed_edge.status != "accepted" and seed_edge.score < config.min_anchor_score:
            continue

        pose_a = Pose2D(x=0.0, y=0.0, rotation_deg=0.0, scale=1.0)
        pose_b = compose_pose(pose_a, seed_edge.pose_a_from_b)
        poly_a = world_shapely_polygon(graph.nodes[a_id], pose_a)
        poly_b = world_shapely_polygon(graph.nodes[b_id], pose_b)

        seed_overlap = polygon_overlap_ratio(poly_a, poly_b)
        if seed_overlap > config.max_placement_overlap_ratio:
            seen_match_ids.add(seed_edge.match_id)
            contradictions.append(
                ContradictionRecord(
                    kind="overlap_conflict",
                    severity="warning",
                    fragment_ids=[a_id, b_id],
                    match_ids=[seed_edge.match_id],
                    overlap_ratio=round(seed_overlap, 4),
                    resolution_action="skipped_overlapping_seed_pair",
                    details=f"Seed join {seed_edge.match_id} overlaps itself ({seed_overlap:.2%}); skipped.",
                )
            )
            continue

        # Place unlocked seed in isolated temporary frame (packed cleanly in Stage 5).
        cid = next_comp_id()
        offset_y = comp_counter * 10000.0
        pose_a = Pose2D(x=0.0, y=offset_y, rotation_deg=0.0, scale=1.0)
        pose_b = compose_pose(pose_a, seed_edge.pose_a_from_b)
        poly_a = world_shapely_polygon(graph.nodes[a_id], pose_a)
        poly_b = world_shapely_polygon(graph.nodes[b_id], pose_b)

        seen_match_ids.add(seed_edge.match_id)
        placed_poses[a_id] = pose_a
        placed_poses[b_id] = pose_b
        placed_polys[a_id] = poly_a
        placed_polys[b_id] = poly_b
        spatial_grid.add(a_id, poly_a)
        spatial_grid.add(b_id, poly_b)
        placed_comp[a_id] = cid
        placed_comp[b_id] = cid
        node_confidence[a_id] = seed_edge.score
        node_confidence[b_id] = seed_edge.score
        active_edges.append(seed_edge)
        record_edge_anchors(seed_edge)

        comp_heap: list[tuple[float, str, str, GraphEdge]] = []
        for nid in (a_id, b_id):
            for edge in graph.adjacency[nid]:
                if edge.match_id not in seen_match_ids:
                    heapq.heappush(comp_heap, (-edge.priority, edge.match_id, nid, edge))
        propagate_from_queue(comp_heap)

    # Stage 2.5: Rescue unplaced fragments that have secondary non-overlapping, non-occupied joins
    for _ in range(3):
        progressed = False
        for nid in sorted(graph.nodes):
            if nid in placed_poses:
                continue
            for edge in graph.adjacency.get(nid, []):
                if edge.score < config.min_edge_score and edge.status != "accepted":
                    continue
                other_id = edge.b_id if edge.a_id == nid else edge.a_id
                if other_id not in placed_poses:
                    continue
                step = edge.directed_from(other_id)
                other_anchor = edge.anchor_a_xy if other_id == edge.a_id else edge.anchor_b_xy
                if is_anchor_occupied(other_id, other_anchor, edge.seam_length_px):
                    continue
                cand_pose = compose_pose(placed_poses[other_id], step.rel_pose)
                cand_poly = world_shapely_polygon(graph.nodes[nid], cand_pose)
                worst_overlap, _ = _max_overlap_with_existing(
                    nid, cand_poly, placed_polys, spatial_grid=spatial_grid
                )
                if worst_overlap <= config.max_placement_overlap_ratio:
                    placed_poses[nid] = cand_pose
                    placed_polys[nid] = cand_poly
                    spatial_grid.add(nid, cand_poly)
                    placed_comp[nid] = placed_comp[other_id]
                    node_confidence[nid] = max(node_confidence.get(nid, 0.0), edge.score)
                    active_edges.append(edge)
                    record_edge_anchors(edge)
                    rejected_for_overlap_ids.discard(nid)
                    unplaced_reasons.pop(nid, None)
                    progressed = True
                    break
        if not progressed:
            break

    if promote_isolated_to_components:
        for nid in sorted(graph.nodes):
            if nid in placed_poses:
                continue
            cid = next_comp_id()
            pose = Pose2D(x=0.0, y=0.0, rotation_deg=0.0, scale=1.0)
            poly = world_shapely_polygon(graph.nodes[nid], pose)
            placed_poses[nid] = pose
            placed_polys[nid] = poly
            spatial_grid.add(nid, poly)
            placed_comp[nid] = cid
            node_confidence[nid] = 0.72
            node_review_reasons.setdefault(nid, []).append("isolated_for_composite_stitching")
            rejected_for_overlap_ids.discard(nid)
            unplaced_reasons.pop(nid, None)

    # Group placed nodes and active edges per component
    comp_nodes: dict[str, list[str]] = {}
    for nid, cid in placed_comp.items():
        comp_nodes.setdefault(cid, []).append(nid)
    for cid in comp_nodes:
        comp_nodes[cid].sort()

    comp_edges: dict[str, list[GraphEdge]] = {cid: [] for cid in comp_nodes}
    for edge in active_edges:
        ca = placed_comp.get(edge.a_id)
        cb = placed_comp.get(edge.b_id)
        if ca and ca == cb:
            comp_edges[ca].append(edge)

    # Stage 4: Local pose refinement over consistent loop closures
    for cid, nids in comp_nodes.items():
        _refine_component_poses(
            nids, comp_edges[cid], placed_poses, locked_ids, graph.nodes, placed_polys, config, spatial_grid=spatial_grid
        )

    # Stage 5: Disconnected component layout normalization & page bounds inference
    canvas_bounds = _pack_disconnected_components(
        comp_nodes, placed_poses, locked_ids, graph.nodes, placed_polys, page_hint, config
    )

    # Recompute post-refinement residuals
    residuals = [
        _compute_seam_residual(placed_poses[e.a_id], placed_poses[e.b_id], e)[0] for e in active_edges if e.a_id in placed_poses and e.b_id in placed_poses
    ]
    mean_residual = round(sum(residuals) / len(residuals), 3) if residuals else 0.0

    # Assemble component groups
    components_out: list[ConnectedComponentGroup] = []
    for cid, nids in sorted(comp_nodes.items()):
        xs: list[float] = []
        ys: list[float] = []
        for nid in nids:
            poly = placed_polys.get(nid)
            if poly is not None:
                bx0, by0, bx1, by1 = poly.bounds
                xs.extend([bx0, bx1])
                ys.extend([by0, by1])
        confs = [node_confidence.get(nid, 0.5) for nid in nids]
        components_out.append(
            ConnectedComponentGroup(
                component_id=cid,
                fragment_ids=nids,
                edge_match_ids=[e.match_id for e in comp_edges[cid]],
                mean_confidence=round(sum(confs) / len(confs), 4) if confs else 0.0,
                bounding_box=[round(min(xs), 2), round(min(ys), 2), round(max(xs), 2), round(max(ys), 2)] if xs else [0, 0, 0, 0],
            )
        )

    # Build final placed list & unplaced list
    placements_out: list[PlacedFragmentPose] = []
    for nid in sorted(placed_poses):
        pose = placed_poses[nid]
        node = graph.nodes[nid]
        reasons = sorted(set(node_review_reasons.get(nid, [])))
        placements_out.append(
            PlacedFragmentPose(
                fragment_id=nid,
                fragment_code=node.fragment_code,
                x=round(pose.x, 3),
                y=round(pose.y, 3),
                rotation=round(pose.rotation_deg, 3),
                scale=round(pose.scale, 4),
                confidence=round(node_confidence.get(nid, 0.5), 4),
                is_locked=nid in locked_ids,
                is_verified=node.is_verified or (nid in locked_ids),
                placement_source="manual" if nid in locked_ids else "automatic",
                component_id=placed_comp[nid],
                needs_review=bool(reasons),
                review_reasons=reasons,
            )
        )

    unplaced_out: list[UnplacedFragmentInfo] = []
    for nid, node in sorted(graph.nodes.items()):
        if nid in placed_poses:
            continue
        best_s = graph.best_score_by_node.get(nid)
        reason = unplaced_reasons.get(nid)
        if not reason:
            if not graph.adjacency.get(nid):
                reason = "no_viable_candidates" if best_s is None else "below_minimum_confidence_threshold"
            else:
                reason = "below_anchor_seed_threshold_or_disconnected"
        unplaced_out.append(
            UnplacedFragmentInfo(
                fragment_id=nid,
                fragment_code=node.fragment_code,
                reason=reason,
                best_candidate_score=round(best_s, 4) if best_s is not None else None,
                candidate_match_ids=graph.all_match_ids_by_node.get(nid, [])[:10],
            )
        )

    ambiguous_ids: list[str] = []
    for c in contradictions:
        ambiguous_ids.extend(c.match_ids)
    for edge in active_edges:
        # Also mark strong active edges on nodes that have a close runner-up for alternative generation
        for endpoint in (edge.a_id, edge.b_id):
            rivals = [e for e in graph.adjacency[endpoint] if e.match_id != edge.match_id and abs(e.score - edge.score) <= 0.12]
            if rivals and edge.status != "accepted":
                ambiguous_ids.append(edge.match_id)

    total_nodes = len(graph.nodes)
    placed_cnt = len(placements_out)
    unplaced_cnt = len(unplaced_out)
    cycle_cnt = sum(1 for c in contradictions if c.kind in ("cycle_closure_mismatch", "locked_anchor_conflict"))
    overlap_cnt = sum(1 for c in contradictions if c.kind == "overlap_conflict")
    accepted_used = sum(1 for e in active_edges if e.status == "accepted")

    mean_conf = sum(p.confidence for p in placements_out) / placed_cnt if placed_cnt else 0.0
    coverage = placed_cnt / total_nodes if total_nodes else 0.0
    conflict_penalty = min(0.6, 0.08 * len(contradictions))
    global_score = round(max(0.0, (0.55 * mean_conf + 0.45 * coverage) - conflict_penalty), 4)

    requires_review = bool(unplaced_cnt > 0 or contradictions or any(p.needs_review for p in placements_out) or len(components_out) > 1)
    notes: list[str] = []
    if len(components_out) > 1:
        notes.append(f"partial_reconstruction:{len(components_out)}_disconnected_components")
    if unplaced_cnt > 0:
        notes.append(f"unplaced_fragments:{unplaced_cnt}_retained_for_review")
    if contradictions:
        notes.append(f"contradictions_detected:{len(contradictions)}")
    if canvas_bounds.exceeds_page_bounds:
        notes.append("canvas_exceeds_configured_page_dimensions")

    diagnostics = SolverDiagnostics(
        nodes_total=total_nodes,
        edges_total=len(graph.edges),
        accepted_edges_used=accepted_used,
        rejected_edges_ignored=graph.rejected_edges_ignored,
        placed_count=placed_cnt,
        unplaced_count=unplaced_cnt,
        component_count=len(components_out),
        cycle_contradictions=cycle_cnt,
        overlap_conflicts=overlap_cnt,
        locked_anchor_count=len(locked_ids),
        global_consistency_score=global_score,
        mean_seam_residual_px=mean_residual,
        requires_manual_review=requires_review,
        notes=notes,
    )

    return _SolveRunOutput(
        placements=placements_out,
        unplaced=unplaced_out,
        components=components_out,
        contradictions=contradictions,
        canvas_bounds=canvas_bounds,
        diagnostics=diagnostics,
        used_match_ids=[e.match_id for e in active_edges],
        ambiguous_match_ids=list(dict.fromkeys(ambiguous_ids)),
        global_score=global_score,
    )


def _finalize_dsu_output(
    dsu: RigidDSU,
    graph: RelationshipGraph,
    page_hint: PageDimensionHint | None,
    config: SolverConfig,
    ambiguous_outer_ids: set[str],
    strategy_label: str,
    promote_isolated: bool = False,
) -> _SolveRunOutput:
    """Convert a RigidDSU state into a refined, packed `_SolveRunOutput` with diagnostics."""
    placed_poses, placed_polys, placed_comp = dsu.materialize_world_state(promote_isolated=promote_isolated)
    max_dim = max((max(n.width, n.height) for n in graph.nodes.values()), default=120.0)
    spatial_grid = _SpatialPolyGrid(cell_size=max(80.0, float(max_dim) * 1.4))
    for nid, poly in placed_polys.items():
        spatial_grid.add(nid, poly)

    comp_nodes: dict[str, list[str]] = {}
    for nid, cid in placed_comp.items():
        comp_nodes.setdefault(cid, []).append(nid)
    for cid in comp_nodes:
        comp_nodes[cid].sort()

    active_edges = [e for e in dsu.active_edges if e.a_id in placed_poses and e.b_id in placed_poses]
    comp_edges: dict[str, list[GraphEdge]] = {cid: [] for cid in comp_nodes}
    for edge in active_edges:
        ca = placed_comp.get(edge.a_id)
        cb = placed_comp.get(edge.b_id)
        if ca and ca == cb:
            comp_edges[ca].append(edge)

    for cid, nids in comp_nodes.items():
        _refine_component_poses(
            nids, comp_edges[cid], placed_poses, dsu.locked_ids, graph.nodes, placed_polys, config, spatial_grid=spatial_grid
        )

    canvas_bounds = _pack_disconnected_components(
        comp_nodes, placed_poses, dsu.locked_ids, graph.nodes, placed_polys, page_hint, config
    )

    residuals = [_compute_seam_residual(placed_poses[e.a_id], placed_poses[e.b_id], e)[0] for e in active_edges]
    mean_residual = round(sum(residuals) / len(residuals), 3) if residuals else 0.0

    # Derive per-node review reasons cleanly from contradictions, low confidence, and close rivals.
    node_review_reasons: dict[str, list[str]] = {nid: [] for nid in graph.nodes}
    for c in dsu.contradictions:
        for fid in c.fragment_ids:
            if fid in node_review_reasons:
                tag = f"{c.kind}:{c.match_ids[0]}" if c.match_ids else c.kind
                node_review_reasons[fid].append(tag)
    for edge in active_edges:
        if edge.status == "accepted":
            continue
        for endpoint in (edge.a_id, edge.b_id):
            if edge.score < 0.65:
                node_review_reasons[endpoint].append(f"low_join_confidence:{edge.score:.2f}")
            rivals = [
                e for e in graph.adjacency.get(endpoint, ()) if e.match_id != edge.match_id and abs(e.score - edge.score) <= 0.12
            ]
            if rivals:
                node_review_reasons[endpoint].append("close_alternative_join_exists")

    components_out: list[ConnectedComponentGroup] = []
    for cid, nids in sorted(comp_nodes.items()):
        xs: list[float] = []
        ys: list[float] = []
        for nid in nids:
            poly = placed_polys.get(nid)
            if poly is not None and poly.bounds:
                bx0, by0, bx1, by1 = poly.bounds
                xs.extend([bx0, bx1])
                ys.extend([by0, by1])
        confs = [dsu.node_confidence.get(nid, 0.5) for nid in nids]
        components_out.append(
            ConnectedComponentGroup(
                component_id=cid,
                fragment_ids=nids,
                edge_match_ids=[e.match_id for e in comp_edges[cid]],
                mean_confidence=round(sum(confs) / len(confs), 4) if confs else 0.0,
                bounding_box=[round(min(xs), 2), round(min(ys), 2), round(max(xs), 2), round(max(ys), 2)] if xs else [0, 0, 0, 0],
            )
        )

    placements_out: list[PlacedFragmentPose] = []
    for nid in sorted(placed_poses):
        pose = placed_poses[nid]
        node = graph.nodes[nid]
        reasons = sorted(set(node_review_reasons.get(nid, [])))
        if promote_isolated and nid not in dsu.locked_ids and not any(e.a_id == nid or e.b_id == nid for e in active_edges):
            reasons.append("isolated_for_composite_stitching")
        placements_out.append(
            PlacedFragmentPose(
                fragment_id=nid,
                fragment_code=node.fragment_code,
                x=round(pose.x, 3),
                y=round(pose.y, 3),
                rotation=round(pose.rotation_deg, 3),
                scale=round(pose.scale, 4),
                confidence=round(dsu.node_confidence.get(nid, 0.72 if promote_isolated else 0.5), 4),
                is_locked=nid in dsu.locked_ids,
                is_verified=node.is_verified or (nid in dsu.locked_ids),
                placement_source="manual" if nid in dsu.locked_ids else "automatic",
                component_id=placed_comp[nid],
                needs_review=bool(reasons),
                review_reasons=reasons,
            )
        )

    unplaced_out: list[UnplacedFragmentInfo] = []
    for nid, node in sorted(graph.nodes.items()):
        if nid in placed_poses:
            continue
        best_s = graph.best_score_by_node.get(nid)
        reason = dsu.unplaced_reasons.get(nid)
        if not reason:
            if not graph.adjacency.get(nid):
                reason = "no_viable_candidates" if best_s is None else "below_minimum_confidence_threshold"
            else:
                reason = "below_anchor_seed_threshold_or_disconnected"
        unplaced_out.append(
            UnplacedFragmentInfo(
                fragment_id=nid,
                fragment_code=node.fragment_code,
                reason=reason,
                best_candidate_score=round(best_s, 4) if best_s is not None else None,
                candidate_match_ids=graph.all_match_ids_by_node.get(nid, [])[:10],
            )
        )

    ambiguous_ids: list[str] = []
    for c in dsu.contradictions:
        ambiguous_ids.extend(c.match_ids)
    for edge in active_edges:
        for endpoint in (edge.a_id, edge.b_id):
            rivals = [e for e in graph.adjacency.get(endpoint, ()) if e.match_id != edge.match_id and abs(e.score - edge.score) <= 0.12]
            if rivals and edge.status != "accepted":
                ambiguous_ids.append(edge.match_id)

    total_nodes = len(graph.nodes)
    placed_cnt = len(placements_out)
    unplaced_cnt = len(unplaced_out)
    cycle_cnt = sum(1 for c in dsu.contradictions if c.kind in ("cycle_closure_mismatch", "locked_anchor_conflict"))
    overlap_cnt = sum(1 for c in dsu.contradictions if c.kind == "overlap_conflict")
    accepted_used = sum(1 for e in active_edges if e.status == "accepted")

    mean_conf = sum(p.confidence for p in placements_out) / placed_cnt if placed_cnt else 0.0
    coverage = placed_cnt / total_nodes if total_nodes else 0.0
    conflict_penalty = min(0.6, 0.08 * len(dsu.contradictions))
    global_score = round(max(0.0, (0.55 * mean_conf + 0.45 * coverage) - conflict_penalty), 4)

    energy = score_layout_state(
        nodes_map=graph.nodes,
        poses=placed_poses,
        polys=placed_polys,
        comp_of=placed_comp,
        active_edges=active_edges,
        contradictions=dsu.contradictions,
        ambiguous_match_ids=ambiguous_outer_ids,
        node_confidence=dsu.node_confidence,
    )

    requires_review = bool(unplaced_cnt > 0 or dsu.contradictions or any(p.needs_review for p in placements_out) or len(components_out) > 1)
    notes: list[str] = [f"strategy:{strategy_label}"] + energy.notes
    if len(components_out) > 1:
        notes.append(f"partial_reconstruction:{len(components_out)}_disconnected_components")
    if unplaced_cnt > 0:
        notes.append(f"unplaced_fragments:{unplaced_cnt}_retained_for_review")
    if dsu.contradictions:
        notes.append(f"contradictions_detected:{len(dsu.contradictions)}")
    if canvas_bounds.exceeds_page_bounds:
        notes.append("canvas_exceeds_configured_page_dimensions")

    diagnostics = SolverDiagnostics(
        nodes_total=total_nodes,
        edges_total=len(graph.edges),
        accepted_edges_used=accepted_used,
        rejected_edges_ignored=graph.rejected_edges_ignored,
        placed_count=placed_cnt,
        unplaced_count=unplaced_cnt,
        component_count=len(components_out),
        cycle_contradictions=cycle_cnt,
        overlap_conflicts=overlap_cnt,
        locked_anchor_count=len(dsu.locked_ids),
        global_consistency_score=global_score,
        mean_seam_residual_px=mean_residual,
        requires_manual_review=requires_review,
        strategy_used=strategy_label,
        notes=notes,
    )

    return _SolveRunOutput(
        placements=placements_out,
        unplaced=unplaced_out,
        components=components_out,
        contradictions=dsu.contradictions,
        canvas_bounds=canvas_bounds,
        diagnostics=diagnostics,
        used_match_ids=[e.match_id for e in active_edges],
        ambiguous_match_ids=list(dict.fromkeys(ambiguous_ids)),
        global_score=global_score,
        energy_score=energy.total,
        strategy_label=strategy_label,
    )


def solve_global_layout(
    nodes: list[SolverFragmentNode],
    edges: list[SolverCandidateEdge],
    locked_anchors: list[LockedPlacementAnchor] | None = None,
    page_hint: PageDimensionHint | None = None,
    config: SolverConfig | None = None,
) -> GlobalSolveResult:
    """Solve globally consistent page layout(s) adaptively for any random piece count N."""
    t0 = time.perf_counter()
    cfg = config or SolverConfig()
    anchors = locked_anchors or []
    ambiguous_outer_ids = {e.match_id for e in edges if e.is_ambiguous_outer and e.status != "accepted"}

    primary_graph = build_relationship_graph(nodes, edges, cfg)
    edge_lookup = {e.match_id: e for e in primary_graph.edges}
    node_areas = {n.fragment_id: max(1.0, float(n.area_px)) for n in nodes}

    def _layout_semantic_compactness(layout_res: _SolveRunOutput) -> float:
        if not layout_res.placements:
            return 0.0
        placed_area = sum(node_areas.get(p.fragment_id, 1.0) for p in layout_res.placements)
        bounds_area = max(1.0, float(layout_res.canvas_bounds.width) * float(layout_res.canvas_bounds.height))
        fill_ratio = min(1.0, placed_area / bounds_area)
        coverage = len(layout_res.placements) / max(1, len(nodes))
        rots = [abs(((p.rotation + 180.0) % 360.0) - 180.0) for p in layout_res.placements]
        rot_coherence = max(0.0, 1.0 - (sum(rots) / max(1, len(rots))) / 90.0)
        min_conf = min(p.confidence for p in layout_res.placements)
        penalty = 0.05 * len(layout_res.contradictions)
        return round(max(0.0, 0.35 * coverage + 0.30 * fill_ratio + 0.20 * rot_coherence + 0.15 * min_conf - penalty), 4)

    def _attach_energy(out: _SolveRunOutput) -> _SolveRunOutput:
        poses_map = {p.fragment_id: Pose2D(p.x, p.y, p.rotation, p.scale) for p in out.placements}
        polys_map = {nid: world_shapely_polygon(primary_graph.nodes[nid], pose) for nid, pose in poses_map.items()}
        comp_map = {p.fragment_id: p.component_id for p in out.placements}
        used_e = [edge_lookup[mid] for mid in out.used_match_ids if mid in edge_lookup]
        conf_map = {p.fragment_id: p.confidence for p in out.placements}
        energy = score_layout_state(
            nodes_map=primary_graph.nodes,
            poses=poses_map,
            polys=polys_map,
            comp_of=comp_map,
            active_edges=used_e,
            contradictions=out.contradictions,
            ambiguous_match_ids=ambiguous_outer_ids,
            node_confidence=conf_map,
        )
        out.energy_score = energy.total
        if not any(n.startswith("energy=") for n in out.diagnostics.notes):
            out.diagnostics.notes.extend(energy.notes)
        return out

    # 1. Baseline greedy deterministic solve (always included to prevent any regression).
    greedy_out = _execute_single_solve(primary_graph, anchors, page_hint, cfg)
    greedy_out.strategy_label = "greedy"
    greedy_out.diagnostics.strategy_used = "greedy"

    if cfg.defer_ambiguous_outer_bridges and ambiguous_outer_ids:
        torn_only_edges = [e for e in edges if not e.is_ambiguous_outer or e.status == "accepted"]
        strong_torn_edges = [e for e in torn_only_edges if e.score >= 0.72 or e.status == "accepted"]
        candidate_torn = strong_torn_edges if strong_torn_edges else torn_only_edges
        if candidate_torn:
            torn_graph = build_relationship_graph(nodes, candidate_torn, cfg)
            torn_primary = _execute_single_solve(
                torn_graph,
                anchors,
                page_hint,
                cfg,
                promote_isolated_to_components=True,
            )
            torn_primary.strategy_label = "greedy_torn_only"
            torn_primary.diagnostics.strategy_used = "greedy_torn_only"
            if (
                len(torn_primary.placements) >= len(greedy_out.placements)
                and len(torn_primary.contradictions) <= len(greedy_out.contradictions)
                and len(torn_primary.components) >= 2
            ):
                greedy_out = torn_primary

    _attach_energy(greedy_out)
    candidate_pool: list[tuple[str, _SolveRunOutput]] = [("Baseline deterministic greedy solve", greedy_out)]

    # 2. Adaptive N-piece Beam Search + RigidDSU + 2-opt repair.
    if cfg.strategy in ("auto", "beam_dsu") and len(nodes) >= 2 and primary_graph.edges:
        beam_candidates, base_label = run_adaptive_beam_search(
            primary_graph,
            anchors,
            cfg,
            ambiguous_match_ids=ambiguous_outer_ids,
        )
        seen_dsu_sigs: set[tuple[str, ...]] = set()
        promote_iso = bool(cfg.defer_ambiguous_outer_bridges and ambiguous_outer_ids)
        for rank_idx, bc in enumerate(beam_candidates):
            repaired_dsu, repaired = repair_dsu_with_2opt(
                bc.dsu,
                primary_graph,
                cfg,
                ambiguous_match_ids=ambiguous_outer_ids,
            )
            sig = repaired_dsu.signature()
            if sig in seen_dsu_sigs:
                continue
            seen_dsu_sigs.add(sig)
            label = f"{base_label}+2opt" if repaired else base_label
            out = _finalize_dsu_output(
                repaired_dsu,
                primary_graph,
                page_hint,
                cfg,
                ambiguous_outer_ids,
                strategy_label=label,
                promote_isolated=promote_iso,
            )
            if out.placements:
                reason = f"Adaptive {label} candidate #{rank_idx + 1}"
                candidate_pool.append((reason, out))

    # 3. Single-edge exclusion alternatives from the baseline for competing-join transparency.
    if cfg.max_alternative_layouts > 1 and greedy_out.ambiguous_match_ids:
        greedy_used_set = set(greedy_out.used_match_ids)
        seen_excl_sigs = {tuple(sorted(o.used_match_ids)) for _, o in candidate_pool}
        attempts = 0
        max_attempts = cfg.max_alternative_layouts * 3
        for cand_exclude in greedy_out.ambiguous_match_ids:
            if attempts >= max_attempts:
                break
            if cand_exclude not in greedy_used_set:
                continue
            attempts += 1
            alt_graph = build_relationship_graph(nodes, edges, cfg, excluded_match_ids={cand_exclude})
            alt_out = _execute_single_solve(alt_graph, anchors, page_hint, cfg)
            alt_out.strategy_label = "greedy_alt"
            alt_out.diagnostics.strategy_used = "greedy_alt"
            sig = tuple(sorted(alt_out.used_match_ids))
            if sig in seen_excl_sigs or not alt_out.placements:
                continue
            seen_excl_sigs.add(sig)
            _attach_energy(alt_out)
            candidate_pool.append((f"Alternative layout excluding contested join {cand_exclude}", alt_out))

    # 4. Deduplicate candidate pool by canonical edge signature and pick the global winner.
    dedup_pool: dict[tuple[str, ...], tuple[str, _SolveRunOutput]] = {}
    for reason, out in candidate_pool:
        sig = tuple(sorted(out.used_match_ids))
        prev = dedup_pool.get(sig)
        if prev is None or out.energy_score > prev[1].energy_score:
            dedup_pool[sig] = (reason, out)

    def _rank_key(item: tuple[str, _SolveRunOutput]) -> tuple[int, float, float, int]:
        out = item[1]
        # Respect explicit defer_ambiguous_outer_bridges separation when coverage ties
        prefer_split = (
            1
            if (
                cfg.defer_ambiguous_outer_bridges
                and ambiguous_outer_ids
                and not any(mid in ambiguous_outer_ids for mid in out.used_match_ids)
            )
            else 0
        )
        return (
            len(out.placements),
            prefer_split * 0.25 + out.energy_score,
            round(out.global_score, 4),
            -len(out.contradictions),
        )

    ranked_pool = sorted(dedup_pool.values(), key=_rank_key, reverse=True)
    winner_reason, winner = ranked_pool[0]

    # Audit pass: ensure unplaced fragments explain *why* they couldn't attach (e.g. overlap conflict)
    # even when a beam state chose to skip the conflicting edge.
    placed_map = {p.fragment_id: Pose2D(p.x, p.y, p.rotation, p.scale) for p in winner.placements}
    placed_polys_audit = {nid: world_shapely_polygon(primary_graph.nodes[nid], pose) for nid, pose in placed_map.items()}
    seen_conflict_match_ids = {mid for c in winner.contradictions for mid in c.match_ids}
    updated_unplaced: list[UnplacedFragmentInfo] = []
    added_overlap = 0
    for u in winner.unplaced:
        reason = u.reason
        if reason != "overlap_contradiction":
            for edge in primary_graph.adjacency.get(u.fragment_id, ()):
                if edge.score < cfg.min_edge_score and edge.status != "accepted":
                    continue
                other_id = edge.b_id if edge.a_id == u.fragment_id else edge.a_id
                if other_id not in placed_map:
                    continue
                step = edge.directed_from(other_id)
                cand_pose = compose_pose(placed_map[other_id], step.rel_pose)
                cand_poly = world_shapely_polygon(primary_graph.nodes[u.fragment_id], cand_pose)
                ov, ov_other = _max_overlap_with_existing(u.fragment_id, cand_poly, placed_polys_audit)
                if ov > cfg.max_placement_overlap_ratio:
                    reason = "overlap_contradiction"
                    if edge.match_id not in seen_conflict_match_ids:
                        seen_conflict_match_ids.add(edge.match_id)
                        winner.contradictions.append(
                            ContradictionRecord(
                                kind="overlap_conflict",
                                severity="warning",
                                fragment_ids=[other_id, u.fragment_id] + ([ov_other] if ov_other and ov_other != other_id else []),
                                match_ids=[edge.match_id],
                                overlap_ratio=round(ov, 4),
                                resolution_action="left_fragment_unplaced",
                                details=(
                                    f"Placing fragment {primary_graph.nodes[u.fragment_id].fragment_code} via edge "
                                    f"{edge.match_id} caused {ov:.2%} polygon overlap; kept unplaced."
                                ),
                            )
                        )
                        added_overlap += 1
                    break
        updated_unplaced.append(u.model_copy(update={"reason": reason}))
    winner.unplaced = updated_unplaced
    if added_overlap > 0:
        winner.diagnostics.overlap_conflicts += added_overlap
        winner.diagnostics.requires_manual_review = True

    # Ensure winner is returned directly as primary (best_layout_index = 0) and keep runners-up in alternatives.
    alternatives: list[AlternativeLayoutSummary] = []
    for idx, (reason, out) in enumerate(ranked_pool[: max(1, cfg.max_alternative_layouts)]):
        alternatives.append(
            AlternativeLayoutSummary(
                layout_index=idx,
                placed_count=len(out.placements),
                unplaced_count=len(out.unplaced),
                global_score=out.global_score,
                semantic_compactness_score=_layout_semantic_compactness(out),
                global_energy_score=out.energy_score,
                contradiction_count=len(out.contradictions),
                reason=reason if idx > 0 else f"Winning layout — {reason}",
                placements=out.placements,
                unplaced_fragments=out.unplaced,
                canvas_bounds=out.canvas_bounds,
            )
        )

    elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    return GlobalSolveResult(
        algorithm_version=SOLVER_VERSION,
        best_layout_index=0,
        placements=winner.placements,
        unplaced_fragments=winner.unplaced,
        components=winner.components,
        contradictions=winner.contradictions,
        alternatives=alternatives,
        canvas_bounds=winner.canvas_bounds,
        diagnostics=winner.diagnostics,
        processing_ms=elapsed_ms,
    )
