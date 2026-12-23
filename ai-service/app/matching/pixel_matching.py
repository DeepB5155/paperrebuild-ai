"""Masked seam color, gradient, texture, and line continuity matching."""

from __future__ import annotations

import math

import numpy as np

from app.feature_extraction.models import BoundaryEdgeSegment
from app.matching.edge_matching import PreparedFragmentCache, transform_points
from app.matching.models import FragmentMatchInput
from app.restoration_content.edge_matching_damaged import (
    evaluate_stain_fold_tolerant_color,
    evaluate_structural_grid_and_diagram_continuity,
)


def _cosine_similarity(vec_a: list[float] | np.ndarray, vec_b: list[float] | np.ndarray, norm_a: float | None = None, norm_b: float | None = None) -> float:
    a = vec_a if isinstance(vec_a, np.ndarray) else np.asarray(vec_a, dtype=np.float64)
    b = vec_b if isinstance(vec_b, np.ndarray) else np.asarray(vec_b, dtype=np.float64)
    if a.size == 0 or a.size != b.size:
        return 0.5
    na = float(np.linalg.norm(a)) if norm_a is None else norm_a
    nb = float(np.linalg.norm(b)) if norm_b is None else norm_b
    if na < 1e-8 or nb < 1e-8:
        return 0.5
    return float(np.clip(float(np.dot(a, b)) / (na * nb), 0.0, 1.0))


def evaluate_visual_and_color_continuity(
    frag_a: FragmentMatchInput,
    frag_b: FragmentMatchInput,
    seg_a: BoundaryEdgeSegment,
    seg_b: BoundaryEdgeSegment,
    rotation_deg: float,
    anchor_b: tuple[float, float],
    anchor_a: tuple[float, float],
    *,
    cache_a: PreparedFragmentCache | None = None,
    cache_b: PreparedFragmentCache | None = None,
    pair_hist_sim: tuple[float, float] | None = None,
) -> tuple[float, float, list[str]]:
    """Compute color_score and visual_score (gradient, texture, and structural line continuation)."""
    notes: list[str] = []

    if len(seg_a.near_edge_mean_rgb) == 3 and len(seg_b.near_edge_mean_rgb) == 3:
        edge_color_sim, stain_tolerated = evaluate_stain_fold_tolerant_color(
            seg_a.near_edge_mean_rgb, seg_b.near_edge_mean_rgb
        )
        if stain_tolerated:
            notes.append("stain_or_fold_luminance_tolerated")
    else:
        edge_color_sim = 0.5

    if pair_hist_sim is not None:
        hist_sim, tex_sim = pair_hist_sim
    else:
        hist_sim = _cosine_similarity(
            cache_a.rgb_hist if cache_a else frag_a.visual.rgb_histogram_24,
            cache_b.rgb_hist if cache_b else frag_b.visual.rgb_histogram_24,
            norm_a=cache_a.rgb_hist_norm if cache_a else None,
            norm_b=cache_b.rgb_hist_norm if cache_b else None,
        )
        tex_sim = _cosine_similarity(
            cache_a.tex_hist if cache_a else frag_a.visual.texture_histogram_8,
            cache_b.tex_hist if cache_b else frag_b.visual.texture_histogram_8,
            norm_a=cache_a.tex_hist_norm if cache_a else None,
            norm_b=cache_b.tex_hist_norm if cache_b else None,
        )

    color_score = round(min(1.0, max(0.0, 0.65 * edge_color_sim + 0.35 * hist_sim)), 4)

    g_a, g_b = seg_a.near_edge_gradient_energy, seg_b.near_edge_gradient_energy
    if max(g_a, g_b) > 1.0:
        grad_sim = min(g_a, g_b) / max(g_a, g_b)
    else:
        grad_sim = 0.65

    # Vectorized structural / table line endpoint alignment across the candidate seam
    line_bonus = 0.0
    pts_a_arr = cache_a.line_anchors_np if cache_a else None
    pts_b_arr = cache_b.line_anchors_np if cache_b else None

    if pts_a_arr is None:
        endpoints_a = [[la.x1, la.y1] for la in frag_a.visual.line_continuity_anchors] + [
            [la.x2, la.y2] for la in frag_a.visual.line_continuity_anchors
        ]
        pts_a_arr = np.asarray(endpoints_a, dtype=np.float64) if endpoints_a else np.zeros((0, 2), dtype=np.float64)

    if pts_b_arr is None:
        endpoints_b = [[lb.x1, lb.y1] for lb in frag_b.visual.line_continuity_anchors] + [
            [lb.x2, lb.y2] for lb in frag_b.visual.line_continuity_anchors
        ]
        pts_b_arr = np.asarray(endpoints_b, dtype=np.float64) if endpoints_b else np.zeros((0, 2), dtype=np.float64)

    has_anchors = pts_a_arr.shape[0] > 0 and pts_b_arr.shape[0] > 0
    if has_anchors:
        tf_b = transform_points(pts_b_arr, rotation_deg, anchor_b, anchor_a)
        diff = tf_b[:, None, :] - pts_a_arr[None, :, :]
        min_pair_dist = float(math.sqrt(float(np.min((diff * diff).sum(axis=2)))))
        if min_pair_dist <= 28.0:
            line_bonus = min(1.0, max(0.15, 1.0 - (min_pair_dist / 28.0)))
            notes.append(f"structural_line_continuity_dist:{min_pair_dist:.1f}px")

        # Ruled-line & grid collinearity across seams (line axis direction + perpendicular offset <= 6px)
        la_list = frag_a.visual.line_continuity_anchors
        lb_list = frag_b.visual.line_continuity_anchors
        if la_list and lb_list:
            n_b = len(lb_list)
            tf_b1 = tf_b[:n_b]
            tf_b2 = tf_b[n_b:]
            collinear_hits = 0
            for idx_a, la in enumerate(la_list):
                va = np.array([la.x2 - la.x1, la.y2 - la.y1], dtype=np.float64)
                lena = float(np.linalg.norm(va))
                if lena < 12.0:
                    continue
                ua = va / lena
                na = np.array([-ua[1], ua[0]], dtype=np.float64)
                pa = np.array([la.x1, la.y1], dtype=np.float64)
                for idx_b in range(n_b):
                    vb = tf_b2[idx_b] - tf_b1[idx_b]
                    lenb = float(np.linalg.norm(vb))
                    if lenb < 12.0:
                        continue
                    ub = vb / lenb
                    cos_ang = abs(float(np.dot(ua, ub)))
                    if cos_ang >= 0.99:  # <= ~8 deg
                        perp = abs(float(np.dot(0.5 * (tf_b1[idx_b] + tf_b2[idx_b]) - pa, na)))
                        if perp <= 6.0:
                            collinear_hits += 1
                            break
            if collinear_hits >= 1:
                ruled_bonus = min(1.0, 0.45 + 0.15 * collinear_hits)
                if ruled_bonus > line_bonus:
                    line_bonus = ruled_bonus
                notes.append(f"ruled_line_collinear_hits:{collinear_hits}")

        struct_score, struct_notes = evaluate_structural_grid_and_diagram_continuity(
            frag_a, frag_b, rotation_deg, anchor_b, anchor_a
        )
        if struct_score is not None:
            line_bonus = max(line_bonus, struct_score)
            notes.extend(struct_notes)

    if has_anchors:
        visual_score = 0.40 * tex_sim + 0.30 * grad_sim + 0.30 * line_bonus
    else:
        visual_score = 0.55 * tex_sim + 0.45 * grad_sim

    return round(min(1.0, max(0.0, visual_score)), 4), color_score, notes
