"""Damaged, folded, stained, and partially missing edge-matching scorers (Phase 17)."""

from __future__ import annotations

import math

import numpy as np

from app.feature_extraction.models import BoundaryEdgeSegment
from app.matching.models import FragmentMatchInput


def _transform_points_local(
    pts: np.ndarray,
    rotation_deg: float,
    anchor_src: tuple[float, float],
    anchor_dst: tuple[float, float],
) -> np.ndarray:
    if pts.size == 0:
        return np.zeros((0, 2), dtype=np.float64)
    rad = np.radians(rotation_deg)
    c, s = float(np.cos(rad)), float(np.sin(rad))
    rot = np.array([[c, -s], [s, c]], dtype=np.float64)
    return ((pts - np.asarray(anchor_src, dtype=np.float64)) @ rot.T) + np.asarray(anchor_dst, dtype=np.float64)


def _trimmed_huber_complement_similarity(
    sig_a: np.ndarray,
    sig_b_rev: np.ndarray,
    delta: float = 0.08,
    keep_fraction: float = 0.72,
) -> tuple[float, float, int]:
    """Compare complementary edge profiles tolerating up to ~28% localized notch/fold damage.

    Tries small local subsequence shifts [-2..+2] so a missing chip at one end or fold compression
    does not misalign the intact portions of a torn edge. Returns (similarity, inlier_ratio, best_shift).
    """
    n = min(sig_a.size, sig_b_rev.size)
    if n < 6:
        return 0.0, 0.0, 0

    best_sim = 0.0
    best_inliers = 0.0
    best_shift = 0
    k = max(4, int(math.ceil(n * keep_fraction)))

    for shift in (-2, -1, 0, 1, 2):
        if shift < 0:
            a_sub = sig_a[-shift:n]
            b_sub = sig_b_rev[: n + shift]
        elif shift > 0:
            a_sub = sig_a[: n - shift]
            b_sub = sig_b_rev[shift:n]
        else:
            a_sub = sig_a[:n]
            b_sub = sig_b_rev[:n]

        if a_sub.size < 4:
            continue

        abs_err = np.abs(a_sub - b_sub)
        # Focus on the best-agreeing core (ignoring localized missing tear notch / crease kink)
        sorted_err = np.sort(abs_err)
        core_k = min(k, sorted_err.size)
        core = sorted_err[:core_k]
        # Huber loss on the undamaged core prevents single outlier bumps from dominating
        huber = np.where(core <= delta, 0.5 * (core**2) / max(delta, 1e-6), core - 0.5 * delta)
        mean_core_err = float(np.mean(huber))
        # Penalty when the edge is completely unrelated vs locally damaged
        inlier_ratio = float(np.mean(abs_err <= 0.14))
        # Normalized complementarity (cosine) prevents low-amplitude / nearly-flat arcs from
        # getting high scores solely because |a - b| <= 0.14 everywhere.
        core_idx = np.argsort(abs_err)[:core_k]
        a_core = a_sub[core_idx]
        b_core = b_sub[core_idx]
        norm_a = float(np.linalg.norm(a_core))
        norm_b = float(np.linalg.norm(b_core))
        cosine = (
            float(np.dot(a_core, b_core) / max(norm_a * norm_b, 1e-8))
            if (norm_a > 1e-6 and norm_b > 1e-6)
            else 0.0
        )
        if cosine < 0.55:
            continue
        cosine_gate = float(np.clip((cosine - 0.55) / 0.45, 0.0, 1.0))
        sim = float(np.exp(-mean_core_err * 18.0)) * (0.72 + 0.28 * inlier_ratio) * cosine_gate
        # Small preference for unshifted match if ties occur
        if shift != 0:
            sim *= 0.985
        if sim > best_sim:
            best_sim = sim
            best_inliers = inlier_ratio
            best_shift = shift

    return float(np.clip(best_sim, 0.0, 1.0)), round(best_inliers, 4), best_shift


def compute_damaged_edge_complement_score(
    seg_a: BoundaryEdgeSegment,
    seg_b: BoundaryEdgeSegment,
    sig_a: np.ndarray,
    sig_b_rev: np.ndarray,
) -> tuple[float, list[str]]:
    """Recover high-confidence torn match score even when up to ~28% of an edge is folded/missing."""
    notes: list[str] = []
    if sig_a.size < 6 or sig_b_rev.size < 6 or seg_a.length_px < 32.0 or seg_b.length_px < 32.0:
        return 0.0, notes

    # Require genuine contour variation; flat straight segments must not look like torn contours.
    rms_a = float(np.sqrt(float(np.mean(sig_a * sig_a))))
    rms_b = float(np.sqrt(float(np.mean(sig_b_rev * sig_b_rev))))
    if rms_a < 0.025 or rms_b < 0.025:
        return 0.0, notes

    trimmed_sim, inlier_ratio, best_shift = _trimmed_huber_complement_similarity(sig_a, sig_b_rev)
    rough_sim = min(seg_a.roughness, seg_b.roughness) / max(seg_a.roughness, seg_b.roughness, 1.0)
    # Slightly softer roughness penalty because folds/stains alter contour jitter along one side
    robust_rough = 0.65 * rough_sim + 0.35 * min(1.0, rough_sim * 1.35)
    robust_score = float(np.clip(0.78 * trimmed_sim + 0.22 * robust_rough, 0.0, 1.0))

    if trimmed_sim >= 0.62 and inlier_ratio >= 0.58:
        notes.append(f"damaged_edge_partial_complement:inliers={inlier_ratio:.2f}")
        if best_shift != 0:
            notes.append(f"damaged_edge_shift_aligned:{best_shift}")

    return round(robust_score, 4), notes


def evaluate_stain_fold_tolerant_color(
    rgb_a: list[float],
    rgb_b: list[float],
) -> tuple[float, bool]:
    """Compare edge paper color tolerating luminance darkening from coffee/ink stains or fold shadows.

    Returns (similarity_0_to_1, stain_or_shadow_tolerance_used).
    """
    if len(rgb_a) != 3 or len(rgb_b) != 3:
        return 0.5, False

    va = np.asarray(rgb_a, dtype=np.float64)
    vb = np.asarray(rgb_b, dtype=np.float64)
    euclid = float(np.linalg.norm(va - vb))
    raw_sim = math.exp(-euclid / 45.0)

    # Chromaticity ratios (normalized by channel sum) stay stable across local darkening/shading
    sa = max(float(va.sum()), 1e-6)
    sb = max(float(vb.sum()), 1e-6)
    chroma_a = va / sa
    chroma_b = vb / sb
    chroma_dist = float(np.linalg.norm(chroma_a - chroma_b))
    lum_ratio = min(sa, sb) / max(sa, sb)

    # If one edge is darker (e.g. fold shadow / translucent stain) yet chromaticity matches closely:
    if euclid > 22.0 and chroma_dist <= 0.085 and lum_ratio >= 0.45:
        chroma_sim = math.exp(-chroma_dist * 16.0) * (0.75 + 0.25 * lum_ratio)
        blended = max(raw_sim, min(0.92, 0.35 * raw_sim + 0.65 * chroma_sim))
        return round(float(np.clip(blended, 0.0, 1.0)), 4), blended > raw_sim + 0.04

    return round(float(np.clip(raw_sim, 0.0, 1.0)), 4), False


def evaluate_structural_grid_and_diagram_continuity(
    frag_a: FragmentMatchInput,
    frag_b: FragmentMatchInput,
    rotation_deg: float,
    anchor_b: tuple[float, float],
    anchor_a: tuple[float, float],
) -> tuple[float | None, list[str]]:
    """Measure collinear + orthogonal table line and diagram stroke orientation continuity across a seam."""
    anchors_a = frag_a.visual.line_continuity_anchors
    anchors_b = frag_b.visual.line_continuity_anchors
    if not anchors_a or not anchors_b:
        return None, []

    notes: list[str] = []
    # Transform both endpoints (start & end) of each line anchor in B into A's coordinate frame
    b_starts = np.asarray([[lb.x1, lb.y1] for lb in anchors_b], dtype=np.float64)
    b_ends = np.asarray([[lb.x2, lb.y2] for lb in anchors_b], dtype=np.float64)
    tf_b_starts = _transform_points_local(b_starts, rotation_deg, anchor_b, anchor_a)
    tf_b_ends = _transform_points_local(b_ends, rotation_deg, anchor_b, anchor_a)

    aligned_pairs = 0
    best_collinear_score = 0.0

    for idx_a, la in enumerate(anchors_a):
        pa0 = np.array([la.x1, la.y1], dtype=np.float64)
        pa1 = np.array([la.x2, la.y2], dtype=np.float64)
        va = pa1 - pa0
        la_len = float(np.linalg.norm(va))
        if la_len < 4.0:
            continue
        ua = va / la_len
        normal_a = np.array([-ua[1], ua[0]], dtype=np.float64)

        for idx_b in range(len(anchors_b)):
            pb0 = tf_b_starts[idx_b]
            pb1 = tf_b_ends[idx_b]
            vb = pb1 - pb0
            lb_len = float(np.linalg.norm(vb))
            if lb_len < 4.0:
                continue
            ub = vb / lb_len

            # Orientation alignment (0 or 180 deg = same line axis)
            cos_theta = abs(float(np.dot(ua, ub)))
            if cos_theta < 0.90:
                continue

            # Nearest endpoint gap and perpendicular lateral offset from A's infinite line
            end_gaps = [
                float(np.linalg.norm(pa0 - pb0)),
                float(np.linalg.norm(pa0 - pb1)),
                float(np.linalg.norm(pa1 - pb0)),
                float(np.linalg.norm(pa1 - pb1)),
            ]
            min_gap = min(end_gaps)
            mid_b = 0.5 * (pb0 + pb1)
            perp_offset = abs(float(np.dot(mid_b - pa0, normal_a)))

            if min_gap <= 36.0 and perp_offset <= 14.0:
                pair_score = (
                    0.45 * cos_theta
                    + 0.35 * max(0.0, 1.0 - min_gap / 36.0)
                    + 0.20 * max(0.0, 1.0 - perp_offset / 14.0)
                )
                aligned_pairs += 1
                best_collinear_score = max(best_collinear_score, pair_score)

    # Also consider gradient orientation continuity for curved/angled diagram strokes
    diag_density_a = frag_a.visual.diagram_stroke_density
    diag_density_b = frag_b.visual.diagram_stroke_density
    if aligned_pairs > 0:
        multi_line_bonus = min(0.12, max(0.0, (aligned_pairs - 1) * 0.04))
        total_struct = float(np.clip(best_collinear_score + multi_line_bonus, 0.0, 1.0))
        if (frag_a.visual.horizontal_line_count + frag_a.visual.vertical_line_count) >= 1 and (
            frag_b.visual.horizontal_line_count + frag_b.visual.vertical_line_count
        ) >= 1:
            notes.append(f"table_grid_line_continuity:pairs={aligned_pairs}")
        elif diag_density_a >= 0.03 or diag_density_b >= 0.03:
            notes.append(f"diagram_stroke_continuity:pairs={aligned_pairs}")
        else:
            notes.append(f"collinear_stroke_continuity:pairs={aligned_pairs}")
        return round(total_struct, 4), notes

    return None, []
