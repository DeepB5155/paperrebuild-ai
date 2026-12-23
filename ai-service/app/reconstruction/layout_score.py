"""Multi-signal global layout energy scorer for comparing arbitrary-N reconstruction states."""

from __future__ import annotations

import math
from dataclasses import dataclass, field

from shapely.geometry import MultiPolygon, Polygon

from app.reconstruction.graph import GraphEdge
from app.reconstruction.models import ContradictionRecord, SolverFragmentNode
from app.reconstruction.transforms import Pose2D, angle_diff_deg, wrap_angle_deg


@dataclass(frozen=True)
class LayoutScoreBreakdown:
    """Decomposed global layout objective in [0, 1] used by Beam Search, 2-opt, and final selection."""

    total: float
    coverage: float
    seam_confidence: float
    rectangularity: float
    torn_ratio: float
    cycle_support: float
    rotation_coherence: float
    contradiction_penalty: float
    aspect_penalty: float
    notes: list[str] = field(default_factory=list)


def _component_rectangularity(
    nids: list[str],
    nodes_map: dict[str, SolverFragmentNode],
    poses: dict[str, Pose2D],
    polys: dict[str, Polygon | None],
) -> tuple[float, float]:
    """Return `(compactness, aspect_penalty)` for a connected component."""
    if not nids:
        return 0.0, 0.0

    xs: list[float] = []
    ys: list[float] = []
    placed_area = 0.0
    valid_polys: list[Polygon] = []
    for nid in nids:
        placed_area += max(1.0, float(nodes_map[nid].area_px))
        poly = polys.get(nid)
        if poly is not None and poly.bounds:
            bx0, by0, bx1, by1 = poly.bounds
            xs.extend((bx0, bx1))
            ys.extend((by0, by1))
            valid_polys.append(poly)
        else:
            p = poses[nid]
            n = nodes_map[nid]
            xs.extend((p.x, p.x + n.width))
            ys.extend((p.y, p.y + n.height))

    if not xs or not ys:
        return 0.0, 0.0

    w = max(1.0, max(xs) - min(xs))
    h = max(1.0, max(ys) - min(ys))
    bbox_area = w * h
    bbox_fill = min(1.0, placed_area / bbox_area)

    # Convex hull fill catches L-shapes & spiky arms even when overall bbox happens to be square-ish.
    hull_fill = bbox_fill
    if len(valid_polys) >= 2 and len(valid_polys) <= 60:
        try:
            hull_area = float(MultiPolygon(valid_polys).convex_hull.area)
            if hull_area > 1.0:
                hull_fill = min(1.0, placed_area / hull_area)
        except Exception:
            hull_fill = bbox_fill

    compactness = 0.65 * bbox_fill + 0.35 * hull_fill

    aspect = max(w / h, h / w)
    # Typical documents span 1:1 to 2.2:1; only penalize extreme skinny strips (> 3.2:1)
    aspect_penalty = min(0.18, max(0.0, (aspect - 3.2) * 0.045)) if len(nids) >= 3 else 0.0
    return compactness, aspect_penalty


def _component_rotation_coherence(nids: list[str], poses: dict[str, Pose2D]) -> float:
    """Measure alignment of fragment rotations around the component's dominant orientation (mod 90° tolerant)."""
    if len(nids) <= 1:
        return 1.0
    rots = [wrap_angle_deg(poses[nid].rotation_deg) for nid in nids]
    # Compute circular mean in 90-degree-folded space (paper edges align at 0/90/180/270),
    # then blend with direct 360-degree coherence so upright consistency still matters.
    sin1 = sum(math.sin(math.radians(r)) for r in rots)
    cos1 = sum(math.cos(math.radians(r)) for r in rots)
    mean1 = math.degrees(math.atan2(sin1, cos1))
    dev1 = sum(abs(angle_diff_deg(r, mean1)) for r in rots) / len(rots)
    coh_360 = max(0.0, 1.0 - dev1 / 90.0)

    sin4 = sum(math.sin(math.radians(4.0 * r)) for r in rots)
    cos4 = sum(math.cos(math.radians(4.0 * r)) for r in rots)
    mean4 = math.degrees(math.atan2(sin4, cos4)) / 4.0
    dev4 = sum(min(abs(angle_diff_deg(r, mean4 + k * 90.0)) for k in (-2, -1, 0, 1, 2)) for r in rots) / len(rots)
    coh_90 = max(0.0, 1.0 - dev4 / 30.0)
    return 0.45 * coh_360 + 0.55 * coh_90


def score_layout_state(
    nodes_map: dict[str, SolverFragmentNode],
    poses: dict[str, Pose2D],
    polys: dict[str, Polygon | None],
    comp_of: dict[str, str],
    active_edges: list[GraphEdge],
    contradictions: list[ContradictionRecord],
    ambiguous_match_ids: set[str] | None = None,
    node_confidence: dict[str, float] | None = None,
) -> LayoutScoreBreakdown:
    """Evaluate a complete or partial reconstruction layout with a unified global energy objective."""
    total_nodes = max(1, len(nodes_map))
    placed_nids = sorted(poses.keys())
    placed_cnt = len(placed_nids)
    coverage = placed_cnt / total_nodes

    if placed_cnt == 0:
        return LayoutScoreBreakdown(
            total=0.0,
            coverage=0.0,
            seam_confidence=0.0,
            rectangularity=0.0,
            torn_ratio=0.0,
            cycle_support=0.0,
            rotation_coherence=0.0,
            contradiction_penalty=0.0,
            aspect_penalty=0.0,
            notes=["empty_layout"],
        )

    # 1. Seam confidence (blend mean edge score + weakest placed node confidence)
    if active_edges:
        mean_edge = sum(min(1.0, max(0.0, e.score)) for e in active_edges) / len(active_edges)
        weakest_edge = min(min(1.0, max(0.0, e.score)) for e in active_edges)
        seam_conf = 0.72 * mean_edge + 0.28 * weakest_edge
    elif node_confidence:
        vals = [node_confidence.get(nid, 0.5) for nid in placed_nids]
        seam_conf = 0.75 * (sum(vals) / len(vals)) + 0.25 * min(vals)
    else:
        seam_conf = 0.5

    # 2. Group placed nodes into components for rectangularity & rotation coherence
    comp_groups: dict[str, list[str]] = {}
    for nid in placed_nids:
        cid = comp_of.get(nid, "C01")
        comp_groups.setdefault(cid, []).append(nid)

    weighted_rect = 0.0
    weighted_rot = 0.0
    worst_aspect_pen = 0.0
    for cid, nids in comp_groups.items():
        w_comp = len(nids) / placed_cnt
        rect, apen = _component_rectangularity(nids, nodes_map, poses, polys)
        rot_c = _component_rotation_coherence(nids, poses)
        weighted_rect += w_comp * rect
        weighted_rot += w_comp * rot_c
        worst_aspect_pen = max(worst_aspect_pen, w_comp * apen)

    # Small penalty for fragmenting into many disconnected clusters when fewer are possible.
    comp_count = len(comp_groups)
    fragmentation_pen = min(0.24, max(0, comp_count - 1) * 0.065) if placed_cnt >= 2 else 0.0

    # 3. Torn-edge vs ambiguous-outer ratio
    amb_set = ambiguous_match_ids or set()
    if active_edges:
        torn_cnt = sum(1 for e in active_edges if e.match_id not in amb_set)
        torn_ratio = torn_cnt / len(active_edges)
    else:
        torn_ratio = 0.0

    # 4. Closed-loop cycle support: extra consistent edges beyond a spanning forest (E - (V - C))
    spanning_edges = max(0, placed_cnt - comp_count)
    extra_cycles = max(0, len(active_edges) - spanning_edges)
    cycle_support = min(1.0, extra_cycles / max(1.0, placed_cnt * 0.45))

    # 5. Contradiction penalty (only penalize active conflicts meaningfully)
    overlap_cnt = sum(1 for c in contradictions if c.kind == "overlap_conflict")
    cycle_cnt = sum(1 for c in contradictions if c.kind == "cycle_closure_mismatch")
    lock_cnt = sum(1 for c in contradictions if c.kind == "locked_anchor_conflict")
    contradiction_penalty = min(0.55, 0.07 * overlap_cnt + 0.045 * cycle_cnt + 0.12 * lock_cnt)

    raw_score = (
        0.30 * coverage
        + 0.26 * seam_conf
        + 0.14 * weighted_rect
        + 0.06 * torn_ratio
        + 0.08 * cycle_support
        + 0.08 * weighted_rot
        + 0.08 * (1.0 if comp_count == 1 else max(0.0, 1.0 - fragmentation_pen * 5.0))
        - contradiction_penalty
        - worst_aspect_pen
        - fragmentation_pen
    )
    total = round(max(0.0, min(1.0, raw_score)), 5)

    notes = [
        f"energy={total:.3f}",
        f"cov={coverage:.2f}",
        f"rect={weighted_rect:.2f}",
        f"seam={seam_conf:.2f}",
        f"cycles={extra_cycles}",
        f"comps={comp_count}",
    ]
    return LayoutScoreBreakdown(
        total=total,
        coverage=round(coverage, 4),
        seam_confidence=round(seam_conf, 4),
        rectangularity=round(weighted_rect, 4),
        torn_ratio=round(torn_ratio, 4),
        cycle_support=round(cycle_support, 4),
        rotation_coherence=round(weighted_rot, 4),
        contradiction_penalty=round(contradiction_penalty, 4),
        aspect_penalty=round(worst_aspect_pen, 4),
        notes=notes,
    )
