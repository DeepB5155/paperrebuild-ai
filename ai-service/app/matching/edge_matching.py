"""Straight and irregular boundary compatibility, transform estimation, and overlap checks."""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np
from shapely.geometry import Polygon

from app.feature_extraction.models import BoundaryEdgeSegment
from app.matching.models import FragmentMatchInput, PairwiseTransformEstimate
from app.restoration_content.edge_matching_damaged import compute_damaged_edge_complement_score


@dataclass(frozen=True)
class PreparedFragmentCache:
    """Per-fragment precomputed arrays and polygons to avoid repeated O(N^2) conversions."""

    poly: Polygon | None
    poly_area: float
    poly_bounds: tuple[float, float, float, float] | None
    pts_np: np.ndarray
    rgb_hist: np.ndarray
    rgb_hist_norm: float
    tex_hist: np.ndarray
    tex_hist_norm: float
    line_anchors_np: np.ndarray
    edge_sigs_rev_neg: dict[int, np.ndarray]
    edge_sigs: dict[int, np.ndarray]
    has_irregular_edges: bool = False


def prepare_fragment_cache(frag: FragmentMatchInput) -> PreparedFragmentCache:
    """Build cached NumPy descriptors and simplified valid Shapely polygon once per fragment."""
    poly_pts = frag.boundary_polygon or frag.geometry.corners
    pts_np = np.asarray(poly_pts, dtype=np.float64) if len(poly_pts) >= 3 else np.zeros((0, 2), dtype=np.float64)
    poly: Polygon | None = None
    poly_area = 0.0
    poly_bounds: tuple[float, float, float, float] | None = None

    if len(poly_pts) >= 3:
        try:
            raw = Polygon(poly_pts)
            if not raw.is_valid:
                raw = raw.buffer(0)
            if not raw.is_empty and raw.area > 1.0:
                # Decimate very dense torn contours slightly for overlap checks (preserving shape within ~1.2px)
                if pts_np.shape[0] > 28:
                    simp = raw.simplify(1.2, preserve_topology=True)
                    if not simp.is_empty and simp.area > 1.0:
                        poly = simp
                        pts_np = np.asarray(simp.exterior.coords[:-1], dtype=np.float64)
                    else:
                        poly = raw
                else:
                    poly = raw
                poly_area = float(poly.area)
                poly_bounds = tuple(float(v) for v in poly.bounds)  # type: ignore[assignment]
        except Exception:
            poly = None

    rgb_h = np.asarray(frag.visual.rgb_histogram_24, dtype=np.float64)
    rgb_norm = float(np.linalg.norm(rgb_h))
    tex_h = np.asarray(frag.visual.texture_histogram_8, dtype=np.float64)
    tex_norm = float(np.linalg.norm(tex_h))

    anchors_pts: list[list[float]] = []
    for la in frag.visual.line_continuity_anchors:
        anchors_pts.append([la.x1, la.y1])
        anchors_pts.append([la.x2, la.y2])
    line_anchors_np = np.asarray(anchors_pts, dtype=np.float64) if anchors_pts else np.zeros((0, 2), dtype=np.float64)

    sigs: dict[int, np.ndarray] = {}
    sigs_rev_neg: dict[int, np.ndarray] = {}
    has_irregular = False
    for seg in frag.edges.segments:
        if seg.edge_class in ("irregular", "mixed") or seg.roughness >= 2.2:
            has_irregular = True
        if seg.shape_signature:
            arr = np.asarray(seg.shape_signature, dtype=np.float64)
            sigs[seg.segment_index] = arr
            sigs_rev_neg[seg.segment_index] = -arr[::-1]

    return PreparedFragmentCache(
        poly=poly,
        poly_area=poly_area,
        poly_bounds=poly_bounds,
        pts_np=pts_np,
        rgb_hist=rgb_h,
        rgb_hist_norm=rgb_norm,
        tex_hist=tex_h,
        tex_hist_norm=tex_norm,
        line_anchors_np=line_anchors_np,
        edge_sigs_rev_neg=sigs_rev_neg,
        edge_sigs=sigs,
        has_irregular_edges=has_irregular,
    )


def transform_points(
    points: list[list[float]] | np.ndarray,
    rotation_deg: float,
    anchor_src: tuple[float, float],
    anchor_dst: tuple[float, float],
) -> np.ndarray:
    """Rotate points around anchor_src and translate so anchor_src maps to anchor_dst."""
    pts = points if isinstance(points, np.ndarray) else np.asarray(points, dtype=np.float64)
    if pts.size == 0:
        return np.zeros((0, 2), dtype=np.float64)
    rad = np.radians(rotation_deg)
    c, s = float(np.cos(rad)), float(np.sin(rad))
    rot = np.array([[c, -s], [s, c]], dtype=np.float64)
    shifted = pts - np.asarray(anchor_src, dtype=np.float64)
    return (shifted @ rot.T) + np.asarray(anchor_dst, dtype=np.float64)


def compute_translation_vector(rotation_deg: float, anchor_src: tuple[float, float], anchor_dst: tuple[float, float]) -> list[float]:
    """Return translation [dx, dy] such that R(theta) * p + t aligns anchor_src onto anchor_dst."""
    rad = np.radians(rotation_deg)
    c, s = float(np.cos(rad)), float(np.sin(rad))
    rx = c * anchor_src[0] - s * anchor_src[1]
    ry = s * anchor_src[0] + c * anchor_src[1]
    return [round(anchor_dst[0] - rx, 2), round(anchor_dst[1] - ry, 2)]


def estimate_overlap_penalty(
    frag_a: FragmentMatchInput,
    frag_b: FragmentMatchInput,
    rotation_deg: float,
    anchor_b: tuple[float, float],
    anchor_a: tuple[float, float],
    *,
    cache_a: PreparedFragmentCache | None = None,
    cache_b: PreparedFragmentCache | None = None,
) -> float:
    """Compute fraction of min(area_A, area_B) that overlaps using AABB pruning before Shapely."""
    pts_b_np = (
        cache_b.pts_np
        if cache_b is not None
        else np.asarray(frag_b.boundary_polygon or frag_b.geometry.corners, dtype=np.float64)
    )
    if pts_b_np.shape[0] < 3:
        return 0.0

    transformed_b = transform_points(pts_b_np, rotation_deg, anchor_b, anchor_a)
    if transformed_b.shape[0] < 3:
        return 0.0

    # Resolve polygon A and bounds (fast cached path if provided)
    if cache_a is not None:
        pa = cache_a.poly
        pa_area = cache_a.poly_area
        pa_bounds = cache_a.poly_bounds
    else:
        poly_a_pts = frag_a.boundary_polygon or frag_a.geometry.corners
        if len(poly_a_pts) < 3:
            return 0.0
        try:
            pa = Polygon(poly_a_pts)
            if not pa.is_valid:
                pa = pa.buffer(0)
            if pa.is_empty or pa.area <= 1.0:
                return 0.0
            pa_area = float(pa.area)
            pa_bounds = tuple(float(v) for v in pa.bounds)  # type: ignore[assignment]
        except Exception:
            return 0.0

    if pa is None or pa_bounds is None or pa_area <= 1.0:
        return 0.0

    # Ultra-fast NumPy rotated AABB check before constructing Polygon for B
    tb_min = transformed_b.min(axis=0)
    tb_max = transformed_b.max(axis=0)
    ax0, ay0, ax1, ay1 = pa_bounds
    if float(tb_max[0]) <= ax0 or ax1 <= float(tb_min[0]) or float(tb_max[1]) <= ay0 or ay1 <= float(tb_min[1]):
        return 0.0

    try:
        pb = Polygon(transformed_b)
        if not pb.is_valid:
            pb = pb.buffer(0)
        if pb.is_empty or pb.area <= 1.0:
            return 0.0
        inter_area = float(pa.intersection(pb).area)
        return round(min(1.0, inter_area / min(pa_area, float(pb.area))), 4)
    except Exception:
        return 0.0


def _clamp01(v: float) -> float:
    return 0.0 if v <= 0.0 else (1.0 if v >= 1.0 else v)


def compute_fast_edge_shape_score(
    seg_a: BoundaryEdgeSegment,
    seg_b: BoundaryEdgeSegment,
    *,
    cache_a: PreparedFragmentCache | None = None,
    cache_b: PreparedFragmentCache | None = None,
) -> tuple[float, float, list[str]]:
    """Compute (len_ratio, edge_score, notes) before running expensive Shapely polygon overlap."""
    len_ratio = min(seg_a.length_px, seg_b.length_px) / max(seg_a.length_px, seg_b.length_px, 1e-6)
    cls_a, cls_b = seg_a.edge_class, seg_b.edge_class
    notes: list[str] = []

    if cls_a == "straight" and cls_b == "straight":
        sig_a = cache_a.edge_sigs.get(seg_a.segment_index) if cache_a else (np.asarray(seg_a.shape_signature, dtype=np.float64) if seg_a.shape_signature else None)
        sig_b_rev = (
            cache_b.edge_sigs_rev_neg.get(seg_b.segment_index)
            if cache_b
            else (-np.asarray(seg_b.shape_signature[::-1], dtype=np.float64) if seg_b.shape_signature else None)
        )
        # Straight-classified edges carry genuine torn contour evidence ONLY when both have measurable wave amplitude & complementary correlation
        has_sig = sig_a is not None and sig_b_rev is not None and sig_a.size > 0 and sig_a.size == sig_b_rev.size
        rms_a = float(np.sqrt(float(np.dot(sig_a, sig_a)) / float(sig_a.size))) if has_sig else 0.0
        rms_b = float(np.sqrt(float(np.dot(sig_b_rev, sig_b_rev)) / float(sig_b_rev.size))) if has_sig else 0.0
        cos_sig = (
            float(np.dot(sig_a, sig_b_rev) / max(float(np.linalg.norm(sig_a) * np.linalg.norm(sig_b_rev)), 1e-8))
            if (has_sig and rms_a >= 0.035 and rms_b >= 0.035)
            else 0.0
        )
        if seg_a.roughness >= 2.0 and seg_b.roughness >= 2.0 and rms_a >= 0.035 and rms_b >= 0.035 and cos_sig >= 0.30:
            diff = sig_a - sig_b_rev
            rmse = float(np.sqrt(float(np.dot(diff, diff)) / float(sig_a.size)))
            complement_sim = float(np.exp(-rmse * 14.0))
            rough_sim = min(seg_a.roughness, seg_b.roughness) / max(seg_a.roughness, seg_b.roughness, 1.0)
            edge_score = _clamp01(0.55 * complement_sim + 0.25 * rough_sim + 0.20 * len_ratio)
            notes.append("rough_cut_contour_compared")
        elif (cache_a and cache_a.has_irregular_edges) or (cache_b and cache_b.has_irregular_edges):
            # Smooth straight outer page borders on torn/mixed pieces must not beat actual torn seams
            edge_score = _clamp01(0.36 + 0.24 * len_ratio)
            notes.append("straight_outer_margin_ambiguous")
        else:
            edge_score = _clamp01(0.55 + 0.30 * len_ratio)
            notes.append("straight_edges_aligned_shape_ambiguous")
    elif (cls_a == "straight" and cls_b == "irregular") or (cls_a == "irregular" and cls_b == "straight"):
        edge_score = min(0.35, max(0.0, 0.25 * len_ratio))
        notes.append("edge_class_mismatch_straight_vs_irregular")
    else:
        sig_a = cache_a.edge_sigs.get(seg_a.segment_index) if cache_a else np.asarray(seg_a.shape_signature, dtype=np.float64)
        sig_b_rev = (
            cache_b.edge_sigs_rev_neg.get(seg_b.segment_index)
            if cache_b
            else -np.asarray(seg_b.shape_signature[::-1], dtype=np.float64)
        )
        if sig_a is not None and sig_b_rev is not None and sig_a.size > 0 and sig_a.size == sig_b_rev.size:
            n_sig = int(sig_a.size)
            best_rmse = float(np.sqrt(float(np.mean((sig_a - sig_b_rev) ** 2))))
            best_cos = float(np.dot(sig_a, sig_b_rev) / max(float(np.linalg.norm(sig_a) * np.linalg.norm(sig_b_rev)), 1e-8))
            # Check small sliding offsets (+/- 2 samples) in case corner clipping shifted torn endpoints
            if n_sig >= 12:
                for shift in (-2, -1, 1, 2):
                    sa = sig_a[max(0, shift) : n_sig + min(0, shift)]
                    sb = sig_b_rev[max(0, -shift) : n_sig + min(0, -shift)]
                    if sa.size < max(8, int(0.75 * n_sig)):
                        continue
                    na_s, nb_s = float(np.linalg.norm(sa)), float(np.linalg.norm(sb))
                    sh_rmse = float(np.sqrt(float(np.mean((sa - sb) ** 2))))
                    sh_cos = float(np.dot(sa, sb) / max(na_s * nb_s, 1e-8))
                    if sh_cos > best_cos and sh_rmse <= best_rmse + 0.02:
                        best_cos = sh_cos
                        best_rmse = min(best_rmse, sh_rmse)

            complement_sim = float(np.exp(-best_rmse * 12.5))
            norm_a = float(np.linalg.norm(sig_a))
            norm_b = float(np.linalg.norm(sig_b_rev))
            rms_a = norm_a / max(1.0, float(n_sig) ** 0.5)
            rms_b = norm_b / max(1.0, float(n_sig) ** 0.5)
            non_complementary = False
            has_flat_margin = (
                ((cls_a == "straight" and rms_a < 0.018) or (cls_b == "straight" and rms_b < 0.018))
                and not (best_cos >= 0.45 and min(rms_a, rms_b) >= 0.015)
            )
            if has_flat_margin and ((cache_a and cache_a.has_irregular_edges) or (cache_b and cache_b.has_irregular_edges)):
                edge_score = _clamp01(0.36 + 0.24 * len_ratio)
                notes.append("straight_outer_margin_ambiguous")
            else:
                if rms_a >= 0.02 and rms_b >= 0.02:
                    if best_cos < -0.10:
                        complement_sim *= 0.25
                        non_complementary = True
                        notes.append("non_complementary_curvature")
                    elif best_cos < 0.20:
                        complement_sim *= 0.65
                rough_sim = min(seg_a.roughness, seg_b.roughness) / max(seg_a.roughness, seg_b.roughness, 1.0)
                edge_score = _clamp01(0.75 * complement_sim + 0.25 * rough_sim)
                # Short / nearly smooth micro-segments without torn roughness cannot uniquely identify a seam
                if max(seg_a.roughness, seg_b.roughness) < 1.0 and min(seg_a.length_px, seg_b.length_px) < 28.0:
                    edge_score = min(edge_score, 0.56)
                    notes.append("smooth_short_edge_ambiguous")
                elif edge_score >= 0.70 and not non_complementary:
                    notes.append("complementary_torn_contour")
                elif not non_complementary and edge_score < 0.72 and sig_a.size >= 6 and float(np.dot(sig_a, sig_b_rev)) > 0.02:
                    dmg_score, dmg_notes = compute_damaged_edge_complement_score(seg_a, seg_b, sig_a, sig_b_rev)
                    if dmg_score > edge_score and dmg_notes:
                        edge_score = max(edge_score, min(0.92, dmg_score))
                        notes.extend(dmg_notes)
                # Sliding sub-curve complement check catches curved/notched seams split unevenly at corners
                if (
                    edge_score < 0.72
                    and min(rms_a, rms_b) >= 0.022
                    and seg_a.edge_class in ("irregular", "mixed")
                    and seg_b.edge_class in ("irregular", "mixed")
                    and n_sig >= 10
                ):
                    sub_len = max(6, int(round(0.65 * n_sig)))
                    best_sub_sim = 0.0
                    for ia in range(0, n_sig - sub_len + 1, 2):
                        sa = sig_a[ia : ia + sub_len]
                        na = float(np.linalg.norm(sa))
                        if na < 0.04:
                            continue
                        for ib in range(0, n_sig - sub_len + 1, 2):
                            sb = sig_b_rev[ib : ib + sub_len]
                            nb = float(np.linalg.norm(sb))
                            if nb < 0.04:
                                continue
                            sc_cos = float(np.dot(sa, sb) / (na * nb))
                            if sc_cos >= 0.72:
                                sc_rmse = float(np.sqrt(float(np.mean((sa - sb) ** 2))))
                                cand_sim = float(np.exp(-sc_rmse * 13.0)) * (0.65 + 0.35 * sc_cos)
                                if cand_sim > best_sub_sim:
                                    best_sub_sim = cand_sim
                    if best_sub_sim > edge_score + 0.04:
                        edge_score = min(0.84, round(best_sub_sim, 4))
                        notes.append("across_corner_subcurve_match")
        else:
            edge_score = round(0.5 * len_ratio, 4)

    return len_ratio, round(edge_score, 4), notes


def evaluate_edge_pair_geometry_and_shape(
    frag_a: FragmentMatchInput,
    frag_b: FragmentMatchInput,
    seg_a: BoundaryEdgeSegment,
    seg_b: BoundaryEdgeSegment,
    rotation_deg: float,
    *,
    cache_a: PreparedFragmentCache | None = None,
    cache_b: PreparedFragmentCache | None = None,
    precomputed_edge: tuple[float, float, list[str]] | None = None,
) -> tuple[float, float, PairwiseTransformEstimate, list[str]]:
    """Evaluate geometry_score, edge_score, transform estimate, and overlap/shape notes."""
    if precomputed_edge is not None:
        len_ratio, edge_score, edge_notes = precomputed_edge
        notes = list(edge_notes)
    else:
        len_ratio, edge_score, notes = compute_fast_edge_shape_score(
            seg_a, seg_b, cache_a=cache_a, cache_b=cache_b
        )

    mid_a = (
        0.5 * (seg_a.start_point[0] + seg_a.end_point[0]),
        0.5 * (seg_a.start_point[1] + seg_a.end_point[1]),
    )
    mid_b = (
        0.5 * (seg_b.start_point[0] + seg_b.end_point[0]),
        0.5 * (seg_b.start_point[1] + seg_b.end_point[1]),
    )

    best_rot = rotation_deg
    best_anchor_a = mid_a
    overlap_ratio = estimate_overlap_penalty(
        frag_a, frag_b, best_rot, mid_b, best_anchor_a, cache_a=cache_a, cache_b=cache_b
    )

    # Fine local boundary registration on irregular/rough cuts or overlapping midpoints so torn teeth
    # slide into non-overlapping flush contact rather than overlapping corner-to-corner.
    if overlap_ratio > 0.002 or seg_a.edge_class != "straight" or seg_b.edge_class != "straight" or max(seg_a.roughness, seg_b.roughness) >= 2.0:
        dx_e = seg_a.end_point[0] - seg_a.start_point[0]
        dy_e = seg_a.end_point[1] - seg_a.start_point[1]
        norm_e = max(1.0, float(np.hypot(dx_e, dy_e)))
        tx_u, ty_u = dx_e / norm_e, dy_e / norm_e
        nx_u, ny_u = -ty_u, tx_u

        # Score candidate anchor shifts minimizing polygon overlap first, then outward separation distance
        def _eval_cand(s_t: float, s_n: float, r_off: float) -> tuple[float, tuple[float, float], float, float]:
            cand_a = (mid_a[0] + s_t * tx_u + s_n * nx_u, mid_a[1] + s_t * ty_u + s_n * ny_u)
            cand_r = rotation_deg + r_off
            ov = estimate_overlap_penalty(
                frag_a, frag_b, cand_r, mid_b, cand_a, cache_a=cache_a, cache_b=cache_b
            )
            # Keep pieces close to the seam without drifting apart
            shift_pen = 0.0012 * (s_t * s_t + s_n * s_n) ** 0.5 + 0.003 * abs(r_off)
            loss = ov * 3.0 + shift_pen
            return loss, cand_a, cand_r, ov

        best_loss, best_anchor_a, best_rot, overlap_ratio = _eval_cand(0.0, 0.0, 0.0)
        if overlap_ratio > 0.004:
            for s_t in (-12.0, -6.0, 0.0, 6.0, 12.0):
                for s_n in (-16.0, -10.0, -5.0, 0.0, 5.0, 10.0, 16.0):
                    if s_t == 0.0 and s_n == 0.0:
                        continue
                    loss, ca_pt, cr, cov = _eval_cand(s_t, s_n, 0.0)
                    if loss < best_loss - 1e-4:
                        best_loss, best_anchor_a, best_rot, overlap_ratio = loss, ca_pt, cr, cov

    translation = compute_translation_vector(best_rot, mid_b, best_anchor_a)

    transform = PairwiseTransformEstimate(
        edge_a_index=seg_a.segment_index,
        edge_b_index=seg_b.segment_index,
        relative_rotation_deg=round(best_rot, 2),
        translation_xy=translation,
        scale=1.0,
        anchor_a_xy=[round(best_anchor_a[0], 2), round(best_anchor_a[1], 2)],
        anchor_b_xy=[round(mid_b[0], 2), round(mid_b[1], 2)],
        seam_length_px=round(0.5 * (seg_a.length_px + seg_b.length_px), 2),
        overlap_penalty_ratio=overlap_ratio,
    )

    overlap_factor = max(0.0, 1.0 - (overlap_ratio * 3.5))
    geometry_score = _clamp01((0.70 * len_ratio + 0.30 * overlap_factor) * overlap_factor)
    if overlap_ratio > 0.08:
        notes.append(f"overlap_warning:{overlap_ratio:.2f}")

    return round(geometry_score, 4), edge_score, transform, notes
