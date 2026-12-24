"""Meaningful pairwise (2-piece) alignment and zipper-tight seamless joining for V2.

Reuses the existing FFT contour cross-correlation + ruled-line phase + ink-ray + text baseline
alignment engine (`find_best_attachment_fft_icp`) and seamless compositor (`_merge_two_composites`),
then runs a coarse-to-fine **Zipper Seam Closer** over small relative angles and translation
offsets to eliminate wide V-shaped/wedge tear canyons and lock the ENTIRE opposing seam at
0-2 px kissing contact while preserving ruled-line and handwriting continuity.
"""

from __future__ import annotations

import math
import time
from dataclasses import dataclass

import cv2
import numpy as np

from app.api.v2_orient import rotate_rgba_preserve_full
from app.rendering.contour_align import (
    compute_ruled_line_phase_score,
    extract_surface_features,
    find_best_attachment_fft_icp,
)
from app.rendering.seamless import _merge_two_composites


@dataclass
class PairJoinResult:
    """Result of finding the best meaningful zipper-tight joint between piece A and piece B."""

    matched: bool
    score: float
    confidence: float
    angle_applied_deg: float
    b_flipped_180: bool
    rel_dx: int
    rel_dy: int
    reason: str
    metrics: dict[str, float]
    merged_rgba: np.ndarray | None
    processing_ms: float


def _build_pair_reason(
    metrics: dict[str, float],
    b_flipped_180: bool,
    gap_closed_px: float,
) -> str:
    """Turn raw alignment metrics into a short, human-readable explanation."""
    cues: list[str] = []
    if metrics.get("torn_torn_px", 0.0) >= 35.0:
        cues.append(f"torn edges lock ({int(metrics['torn_torn_px'])} px)")
    elif metrics.get("touch_px", 0.0) >= 25.0:
        cues.append(f"edges touch ({int(metrics['touch_px'])} px)")

    if metrics.get("line_phase_score", 0.0) >= 0.30 or metrics.get("line_hits", 0.0) >= 8.0:
        cues.append("ruled lines continue")

    if metrics.get("stroke_hits", 0.0) >= 8.0 or metrics.get("text_corr", 0.0) >= 0.22:
        cues.append("handwriting/strokes align")

    if metrics.get("ray_hits", 0.0) >= 1.0:
        cues.append(f"{int(metrics['ray_hits'])} line/cross-out ray(s) connect")

    if metrics.get("tone_score", 0.0) >= 0.35:
        cues.append("paper tone matches")

    if gap_closed_px >= 1.0:
        cues.append(f"zipper-closed {gap_closed_px:.1f} px seam gap")

    if b_flipped_180:
        cues.append("flipped Piece B 180° for best fit")

    if not cues:
        cues.append("weak contour contact — review before keeping")

    return " + ".join(cues).capitalize() + "."


def _score_to_confidence(score: float, metrics: dict[str, float]) -> float:
    """Map raw unbounded FFT+ICP alignment score to an intuitive 0.05-0.99 confidence value."""
    base_sig = 1.0 / (1.0 + math.exp(-(score - 420.0) / 360.0))
    bonus = 0.0
    if metrics.get("torn_torn_px", 0.0) >= 40.0:
        bonus += 0.06
    if metrics.get("line_phase_score", 0.0) >= 0.35:
        bonus += 0.06
    if metrics.get("stroke_hits", 0.0) >= 10.0:
        bonus += 0.05
    if metrics.get("ray_hits", 0.0) >= 1.0:
        bonus += 0.04
    if metrics.get("gap_p75_px", 0.0) > 16.0:
        bonus -= 0.08
    if metrics.get("overlap_px", 0.0) > 700.0:
        bonus -= 0.06
    return round(float(max(0.05, min(0.99, base_sig + bonus))), 3)


def _downscale_rgba(rgba: np.ndarray, scale: float) -> np.ndarray:
    h, w = rgba.shape[:2]
    nw = max(12, int(round(w * scale)))
    nh = max(12, int(round(h * scale)))
    return cv2.resize(rgba, (nw, nh), interpolation=cv2.INTER_AREA)


def _measure_seam_gap_stats(
    m_a_canvas: np.ndarray,
    dist_a: np.ndarray,
    b_rim_ys: np.ndarray,
    b_rim_xs: np.ndarray,
    bx0: int,
    by0: int,
    near_cap_px: float,
) -> tuple[float, float, float, float]:
    """Compute honest opposing-seam gap statistics (never fooled by a single touching corner).

    Returns (gap_p50, gap_p75, close_3px_count, close_6px_count).
    """
    ch, cw = m_a_canvas.shape
    rys = b_rim_ys + by0
    rxs = b_rim_xs + bx0
    inb = (rys >= 0) & (rys < ch) & (rxs >= 0) & (rxs < cw)
    if not np.any(inb):
        return 999.0, 999.0, 0.0, 0.0
    dists = dist_a[rys[inb], rxs[inb]]
    near = dists <= near_cap_px
    if int(np.count_nonzero(near)) < 10:
        return 999.0, 999.0, 0.0, 0.0
    nd = dists[near]
    p50 = float(np.percentile(nd, 50.0))
    p75 = float(np.percentile(nd, 75.0))
    c3 = float(np.count_nonzero(nd <= 3.0))
    c6 = float(np.count_nonzero(nd <= 6.0))
    return p50, p75, c3, c6


def _zipper_align_and_close_seam(
    rgba_a: np.ndarray,
    rgba_b_init: np.ndarray,
    rel_dx_init: int,
    rel_dy_init: int,
) -> tuple[np.ndarray, int, int, float, float, float]:
    """Coarse-to-fine zipper closer eliminating wedge/V-shaped gaps along the whole torn seam.

    Searches small relative angles [-5..+5 deg] and a wide translation window (+-68 px at 0.5x,
    then full-res 1 px polish) optimizing:
      - continuous kissing contact along the ENTIRE opposing tear (p50 + p75 gap, close_3px)
      - tiny trapped canyon/hole area between A and B
      - ruled-line continuity & phase match across the seam
      - handwriting/stroke continuity across the seam
      - tight overlap guard (allows tiny torn fiber overlap, blocks heavy smashing)

    Returns (best_b_rot, best_dx, best_dy, gap_p50_before, gap_p50_after, gap_p75_after).
    """
    h1, w1 = rgba_a.shape[:2]
    m_a_raw = rgba_a[:, :, 3] > 0
    if int(np.count_nonzero(m_a_raw)) < 50:
        return rgba_b_init, rel_dx_init, rel_dy_init, 0.0, 0.0, 0.0

    bgr_a = cv2.cvtColor(rgba_a[:, :, :3], cv2.COLOR_RGB2BGR)
    feat_a_full = extract_surface_features(bgr_a, m_a_raw, extract_rays=False)

    # First measure initial honest p50 gap (full-res) so UI shows true before -> after
    k3 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
    k9 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9))

    def _full_p50_and_p75(b_rgba: np.ndarray, dx: int, dy: int) -> tuple[float, float]:
        hb, wb = b_rgba.shape[:2]
        mb = b_rgba[:, :, 3] > 0
        pad = 24
        min_x = min(0, dx) - pad
        min_y = min(0, dy) - pad
        max_x = max(w1, dx + wb) + pad
        max_y = max(h1, dy + hb) + pad
        cw, ch = max_x - min_x, max_y - min_y
        if cw <= 0 or ch <= 0 or cw * ch > 8_000_000:
            return 0.0, 0.0
        ma_c = np.zeros((ch, cw), dtype=np.uint8)
        ma_c[-min_y : -min_y + h1, -min_x : -min_x + w1] = m_a_raw.astype(np.uint8)
        dist_a_f = cv2.distanceTransform((1 - ma_c).astype(np.uint8), cv2.DIST_L2, 5)
        b_rim = mb & (~(cv2.erode(mb.astype(np.uint8), k3, iterations=1) > 0))
        bys, bxs = np.where(b_rim)
        p50, p75, _, _ = _measure_seam_gap_stats(ma_c, dist_a_f, bys, bxs, dx - min_x, dy - min_y, 75.0)
        return (0.0 if p50 > 900 else p50), (0.0 if p75 > 900 else p75)

    gap_p50_before, gap_p75_before = _full_p50_and_p75(rgba_b_init, rel_dx_init, rel_dy_init)
    # Already ultra-tight along the entire tear? Skip heavy search.
    if gap_p50_before <= 1.2 and gap_p75_before <= 2.6:
        return rgba_b_init, rel_dx_init, rel_dy_init, round(gap_p50_before, 2), round(gap_p50_before, 2), round(gap_p75_before, 2)

    # ---------- STAGE 1: Coarse-wide Zipper Search (0.5x scale, +-5 deg, +-64 px) ----------
    sc_w = min(0.50, 340.0 / float(max(h1, w1, rgba_b_init.shape[0], rgba_b_init.shape[1])))
    rgba_a_s = _downscale_rgba(rgba_a, sc_w)
    ha_s, wa_s = rgba_a_s.shape[:2]
    m_a_s = rgba_a_s[:, :, 3] > 0
    area_a_s = int(np.count_nonzero(m_a_s))
    bgr_a_s = cv2.cvtColor(rgba_a_s[:, :, :3], cv2.COLOR_RGB2BGR)
    feat_a_s = extract_surface_features(bgr_a_s, m_a_s, extract_rays=False)

    # Work window around the FFT-ICP initial pose
    search_rad_full = 68
    search_rad_s = max(12, int(round(search_rad_full * sc_w)))
    max_hb0 = max(int(round(rgba_b_init.shape[0] * sc_w)), int(round(rgba_b_init.shape[1] * sc_w)))
    pad_s = search_rad_s + max_hb0 + 24
    init_dx_s = int(round(rel_dx_init * sc_w))
    init_dy_s = int(round(rel_dy_init * sc_w))

    min_x_s = min(0, init_dx_s) - pad_s
    min_y_s = min(0, init_dy_s) - pad_s
    max_x_s = max(wa_s, init_dx_s + max_hb0) + pad_s
    max_y_s = max(ha_s, init_dy_s + max_hb0) + pad_s
    cw_s = max_x_s - min_x_s
    ch_s = max_y_s - min_y_s
    ax0_s, ay0_s = -min_x_s, -min_y_s

    ma_canvas_s = np.zeros((ch_s, cw_s), dtype=np.uint8)
    ma_canvas_s[ay0_s : ay0_s + ha_s, ax0_s : ax0_s + wa_s] = m_a_s.astype(np.uint8)
    dist_a_s = cv2.distanceTransform((1 - ma_canvas_s).astype(np.uint8), cv2.DIST_L2, 5)
    # Also precompute A's own rim so we measure gap SYMMETRICALLY (A->B and B->A)!
    a_rim_s = m_a_s & (~(cv2.erode(m_a_s.astype(np.uint8), k3, iterations=1) > 0))
    a_rim_ys_s, a_rim_xs_s = np.where(a_rim_s)
    a_rim_ys_c = a_rim_ys_s + ay0_s
    a_rim_xs_c = a_rim_xs_s + ax0_s

    k5 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))
    la_s = np.zeros((ch_s, cw_s), dtype=np.uint8)
    la_s[ay0_s : ay0_s + ha_s, ax0_s : ax0_s + wa_s] = feat_a_s.line_mask.astype(np.uint8)
    la_near_s = cv2.dilate(la_s, k5, iterations=1) > 0

    sa_s = np.zeros((ch_s, cw_s), dtype=np.uint8)
    sa_s[ay0_s : ay0_s + ha_s, ax0_s : ax0_s + wa_s] = feat_a_s.stroke_mask.astype(np.uint8)
    sa_near_s = cv2.dilate(sa_s, k5, iterations=1) > 0

    # Precompute A's own internal close holes (to ignore A's own concavities)
    k_hole_s = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (max(15, int(round(68 * sc_w))) | 1, max(15, int(round(68 * sc_w))) | 1))
    hole_a_only = int(np.count_nonzero((cv2.morphologyEx(m_a_s.astype(np.uint8), cv2.MORPH_CLOSE, k_hole_s) > 0) & (~m_a_s)))

    # Keep small search around 0 deg first + gentle angle tweaks to fix V-shaped wedge gaps
    angle_offsets = [-4.5, -3.0, -1.5, 0.0, 1.5, 3.0, 4.5]
    coarse_best: list[tuple[float, float, int, int, np.ndarray]] = []
    near_cap_s = max(18.0, 68.0 * sc_w)

    for da in angle_offsets:
        b_rot_full = rgba_b_init if da == 0.0 else rotate_rgba_preserve_full(rgba_b_init, da, padding_px=4)
        b_s = _downscale_rgba(b_rot_full, sc_w)
        hb_s, wb_s = b_s.shape[:2]
        mb_s = b_s[:, :, 3] > 0
        area_b_s = int(np.count_nonzero(mb_s))
        if area_b_s < 25:
            continue
        min_area_s = max(1, min(area_a_s, area_b_s))
        max_ov_s = max(10.0, 0.048 * float(min_area_s))
        soft_ov_s = max(4.0, 0.015 * float(min_area_s))

        bgr_b_s = cv2.cvtColor(b_s[:, :, :3], cv2.COLOR_RGB2BGR)
        feat_b_s = extract_surface_features(bgr_b_s, mb_s, extract_rays=False)
        b_rim_s = mb_s & (~(cv2.erode(mb_s.astype(np.uint8), k3, iterations=1) > 0))
        b_rim_ys, b_rim_xs = np.where(b_rim_s)
        b_fg_ys, b_fg_xs = np.where(mb_s)
        b_seam = cv2.dilate(b_rim_s.astype(np.uint8), k5, iterations=1) > 0
        b_l_ys, b_l_xs = np.where(feat_b_s.line_mask & b_seam)
        b_s_ys, b_s_xs = np.where(feat_b_s.stroke_mask & b_seam)

        hole_b_only = int(np.count_nonzero((cv2.morphologyEx(mb_s.astype(np.uint8), cv2.MORPH_CLOSE, k_hole_s) > 0) & (~mb_s)))
        dist_b_s_local = cv2.distanceTransform((1 - mb_s.astype(np.uint8)), cv2.DIST_L2, 5)

        # Keep center shifted appropriately when angle rotation slightly changes B's cropped bbox size
        dw_half = int(round((rgba_b_init.shape[1] - b_rot_full.shape[1]) * 0.5 * sc_w))
        dh_half = int(round((rgba_b_init.shape[0] - b_rot_full.shape[0]) * 0.5 * sc_w))
        base_cx = init_dx_s + dw_half
        base_cy = init_dy_s + dh_half

        step_s = 3
        best_ang_tuple: tuple[float, float, int, int, np.ndarray] | None = None
        for dy_off in range(-search_rad_s, search_rad_s + 1, step_s):
            for dx_off in range(-search_rad_s, search_rad_s + 1, step_s):
                dx_s = base_cx + dx_off
                dy_s = base_cy + dy_off
                bx0 = dx_s - min_x_s
                by0 = dy_s - min_y_s
                if bx0 < 0 or by0 < 0 or (bx0 + wb_s) > cw_s or (by0 + hb_s) > ch_s:
                    continue

                ov_px = float(np.count_nonzero(ma_canvas_s[b_fg_ys + by0, b_fg_xs + bx0]))
                if ov_px > max_ov_s:
                    continue

                # Symmetric opposing seam gaps: B->A AND A->B
                p50_b, p75_b, c3_b, c6_b = _measure_seam_gap_stats(
                    ma_canvas_s, dist_a_s, b_rim_ys, b_rim_xs, bx0, by0, near_cap_s
                )
                if p50_b > 900.0 or (c3_b + c6_b) < 6.0:
                    continue

                # Quick A->B gap check (catches jagged teeth poking into blank canyons)
                ay_in_b = a_rim_ys_c - by0
                ax_in_b = a_rim_xs_c - bx0
                in_bb = (ay_in_b >= 0) & (ay_in_b < hb_s) & (ax_in_b >= 0) & (ax_in_b < wb_s)
                if np.any(in_bb):
                    ad = dist_b_s_local[ay_in_b[in_bb], ax_in_b[in_bb]]
                    a_near = ad <= near_cap_s
                    if int(np.count_nonzero(a_near)) >= 10:
                        nd_a = ad[a_near]
                        p50_a = float(np.percentile(nd_a, 50.0))
                        p75_a = float(np.percentile(nd_a, 75.0))
                        c3_a = float(np.count_nonzero(nd_a <= 3.0))
                    else:
                        p50_a, p75_a, c3_a = p50_b, p75_b, 0.0
                else:
                    p50_a, p75_a, c3_a = p50_b, p75_b, 0.0

                sym_p50 = 0.5 * (p50_b + p50_a)
                sym_p75 = 0.5 * (p75_b + p75_a)
                kiss_total = c3_b + c3_a

                l_hits = (
                    float(np.count_nonzero(la_near_s[b_l_ys + by0, b_l_xs + bx0]))
                    if b_l_ys.size > 0
                    else 0.0
                )
                s_hits = (
                    float(np.count_nonzero(sa_near_s[b_s_ys + by0, b_s_xs + bx0]))
                    if b_s_ys.size > 0
                    else 0.0
                )

                # Trapped canyon/hole area check only on promising contacts
                hole_pen = 0.0
                if kiss_total >= 14.0 and sym_p50 <= 12.0:
                    ux0 = max(0, min(ax0_s, bx0) - 4)
                    uy0 = max(0, min(ay0_s, by0) - 4)
                    ux1 = min(cw_s, max(ax0_s + wa_s, bx0 + wb_s) + 4)
                    uy1 = min(ch_s, max(ay0_s + ha_s, by0 + hb_s) + 4)
                    union_u8 = ma_canvas_s[uy0:uy1, ux0:ux1].copy()
                    b_sub_y0, b_sub_x0 = by0 - uy0, bx0 - ux0
                    union_u8[b_sub_y0 : b_sub_y0 + hb_s, b_sub_x0 : b_sub_x0 + wb_s] |= mb_s.astype(np.uint8)
                    closed_u8 = cv2.morphologyEx(union_u8, cv2.MORPH_CLOSE, k_hole_s)
                    hole_between = max(0, int(np.count_nonzero((closed_u8 > 0) & (union_u8 == 0))) - hole_a_only - hole_b_only)
                    hole_pen = float(hole_between) * 0.48

                # Gentle prior so tiny angles stay preferred when seam fits are equal
                angle_prior = -abs(da) * 6.0
                excess_ov = max(0.0, ov_px - soft_ov_s)
                sc_val = (
                    kiss_total * 5.8
                    + c6_b * 1.4
                    - sym_p50 * 42.0
                    - sym_p75 * 28.0
                    + l_hits * 7.5
                    + s_hits * 6.5
                    - hole_pen
                    - ov_px * 0.25
                    - excess_ov * 3.8
                    + angle_prior
                )

                if best_ang_tuple is None or sc_val > best_ang_tuple[0]:
                    best_ang_tuple = (
                        sc_val,
                        da,
                        int(round(dx_s / sc_w)),
                        int(round(dy_s / sc_w)),
                        b_rot_full,
                    )
        if best_ang_tuple is not None:
            coarse_best.append(best_ang_tuple)

    if not coarse_best:
        return rgba_b_init, rel_dx_init, rel_dy_init, round(gap_p50_before, 2), round(gap_p50_before, 2), round(gap_p75_before, 2)

    coarse_best.sort(key=lambda t: -t[0])

    # ---------- STAGE 2: Full-resolution 1 px zipper polish on top 2 angle candidates ----------
    best_final: tuple[float, np.ndarray, int, int, float, float] | None = None
    for _, da, est_dx, est_dy, b_rot_full in coarse_best[:2]:
        hb, wb = b_rot_full.shape[:2]
        mb = b_rot_full[:, :, 3] > 0
        area_b = int(np.count_nonzero(mb))
        min_area = max(1, min(int(np.count_nonzero(m_a_raw)), area_b))
        max_ov = max(20.0, 0.036 * float(min_area))
        soft_ov = max(8.0, 0.012 * float(min_area))

        bgr_b = cv2.cvtColor(b_rot_full[:, :, :3], cv2.COLOR_RGB2BGR)
        feat_b = extract_surface_features(bgr_b, mb, extract_rays=False)

        rad_f = 10
        pad_f = rad_f + 16
        min_x = min(0, est_dx) - pad_f
        min_y = min(0, est_dy) - pad_f
        max_x = max(w1, est_dx + wb) + pad_f
        max_y = max(h1, est_dy + hb) + pad_f
        cw, ch = max_x - min_x, max_y - min_y
        if cw <= 0 or ch <= 0 or cw * ch > 10_000_000:
            continue
        ax0, ay0 = -min_x, -min_y

        ma_c = np.zeros((ch, cw), dtype=np.uint8)
        ma_c[ay0 : ay0 + h1, ax0 : ax0 + w1] = m_a_raw.astype(np.uint8)
        dist_a_f = cv2.distanceTransform((1 - ma_c).astype(np.uint8), cv2.DIST_L2, 5)

        la_c = np.zeros((ch, cw), dtype=np.uint8)
        la_c[ay0 : ay0 + h1, ax0 : ax0 + w1] = feat_a_full.line_mask.astype(np.uint8)
        la_near = cv2.dilate(la_c, k9, iterations=1) > 0

        sa_c = np.zeros((ch, cw), dtype=np.uint8)
        sa_c[ay0 : ay0 + h1, ax0 : ax0 + w1] = feat_a_full.stroke_mask.astype(np.uint8)
        sa_near = cv2.dilate(sa_c, k9, iterations=1) > 0

        b_rim = mb & (~(cv2.erode(mb.astype(np.uint8), k3, iterations=1) > 0))
        b_rim_ys, b_rim_xs = np.where(b_rim)
        b_seam = cv2.dilate(b_rim.astype(np.uint8), k9, iterations=1) > 0
        b_l_ys, b_l_xs = np.where(feat_b.line_mask & b_seam)
        b_s_ys, b_s_xs = np.where(feat_b.stroke_mask & b_seam)

        b_fg_ys, b_fg_xs = np.where(mb)
        if b_fg_ys.size > 30_000:
            stride = max(2, int(math.sqrt(b_fg_ys.size / 20_000)))
            b_fg_ye, b_fg_xe = b_fg_ys[::stride], b_fg_xs[::stride]
            ev_scale = float(b_fg_ys.size) / float(b_fg_ye.size)
        else:
            b_fg_ye, b_fg_xe = b_fg_ys, b_fg_xs
            ev_scale = 1.0

        def _eval_full(dx: int, dy: int) -> tuple[float, float, float] | None:
            bx0 = dx - min_x
            by0 = dy - min_y
            if bx0 < 0 or by0 < 0 or (bx0 + wb) > cw or (by0 + hb) > ch:
                return None
            ov = float(np.count_nonzero(ma_c[b_fg_ye + by0, b_fg_xe + bx0])) * ev_scale
            if ov > max_ov:
                return None
            p50, p75, c3, c6 = _measure_seam_gap_stats(ma_c, dist_a_f, b_rim_ys, b_rim_xs, bx0, by0, 75.0)
            if p50 > 900.0:
                return None
            l_hits = float(np.count_nonzero(la_near[b_l_ys + by0, b_l_xs + bx0])) if b_l_ys.size > 0 else 0.0
            s_hits = float(np.count_nonzero(sa_near[b_s_ys + by0, b_s_xs + bx0])) if b_s_ys.size > 0 else 0.0
            excess_ov = max(0.0, ov - soft_ov)

            phase_sc = 0.0
            if (
                feat_a_full.line_axis_deg is not None
                and feat_a_full.line_spacing_px is not None
                and feat_b.line_phase_offsets is not None
                and feat_a_full.line_phase_offsets is not None
            ):
                phase_sc = compute_ruled_line_phase_score(
                    feat_a_full.line_phase_offsets,
                    feat_b.line_phase_offsets,
                    feat_a_full.line_axis_deg,
                    feat_a_full.line_spacing_px,
                    dx,
                    dy,
                )

            sc = (
                c3 * 4.5
                + c6 * 1.1
                - p50 * 65.0
                - p75 * 42.0
                + l_hits * 3.2
                + s_hits * 3.8
                + phase_sc * 420.0
                - ov * 0.14
                - excess_ov * 2.4
                - abs(da) * 8.0
            )
            return sc, p50, p75

        # Stride-2 sweep across +-10 px, then 1 px polish around winner
        local_best: tuple[float, int, int, float, float] | None = None
        for ddy in range(-rad_f, rad_f + 1, 2):
            for ddx in range(-rad_f, rad_f + 1, 2):
                ev = _eval_full(est_dx + ddx, est_dy + ddy)
                if ev is None:
                    continue
                if local_best is None or ev[0] > local_best[0]:
                    local_best = (ev[0], est_dx + ddx, est_dy + ddy, ev[1], ev[2])

        if local_best is None:
            continue

        _, bx, by, bp50, bp75 = local_best
        bsc = local_best[0]
        for ddy in range(-2, 3):
            for ddx in range(-2, 3):
                if ddx == 0 and ddy == 0:
                    continue
                ev = _eval_full(bx + ddx, by + ddy)
                if ev is not None and ev[0] > bsc:
                    bsc, bx, by, bp50, bp75 = ev[0], bx + ddx, by + ddy, ev[1], ev[2]

        if best_final is None or bsc > best_final[0]:
            best_final = (bsc, b_rot_full, bx, by, bp50, bp75)

    if best_final is None:
        return rgba_b_init, rel_dx_init, rel_dy_init, round(gap_p50_before, 2), round(gap_p50_before, 2), round(gap_p75_before, 2)

    _, b_best, best_dx, best_dy, p50_after, p75_after = best_final
    return b_best, best_dx, best_dy, round(gap_p50_before, 2), round(p50_after, 2), round(p75_after, 2)


def join_two_pieces_rgba(
    rgba_a: np.ndarray,
    rgba_b: np.ndarray,
    *,
    allow_b_flip_180: bool = False,
    allow_free_rotation: bool = False,
    equalize_exposure: bool = True,
    render_composite: bool = True,
    snug_close_gaps: bool = True,
) -> PairJoinResult:
    """Find the strongest meaningful physical + visual zipper-tight seam between two pieces."""
    t0 = time.perf_counter()

    candidates: list[tuple[bool, np.ndarray, bool]] = [(False, rgba_b, not allow_free_rotation)]
    if allow_b_flip_180 and not allow_free_rotation:
        flipped_b = rotate_rgba_preserve_full(rgba_b, 180.0, padding_px=6)
        candidates.append((True, flipped_b, True))

    best_tuple: tuple[float, bool, np.ndarray, int, int, dict[str, float]] | None = None

    for flipped, cand_b, prealigned in candidates:
        res = find_best_attachment_fft_icp(
            rgba_a,
            cand_b,
            orient_prealigned=prealigned,
            max_ov_ratio=0.028,
        )
        if res is None:
            continue
        b_rot, rel_dx, rel_dy, score, metrics = res
        if best_tuple is None or score > best_tuple[0]:
            best_tuple = (float(score), flipped, b_rot, int(rel_dx), int(rel_dy), metrics)

    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    if best_tuple is None:
        return PairJoinResult(
            matched=False,
            score=-1.0e9,
            confidence=0.0,
            angle_applied_deg=0.0,
            b_flipped_180=False,
            rel_dx=0,
            rel_dy=0,
            reason="No valid non-overlapping contour contact found between these two pieces.",
            metrics={},
            merged_rgba=None,
            processing_ms=round(elapsed_ms, 1),
        )

    score, flipped, b_rot, rel_dx, rel_dy, metrics = best_tuple
    gap_before, gap_after, gap_p75_after = 0.0, 0.0, 0.0
    if snug_close_gaps and render_composite:
        # Run full zipper closer on the merged pairs being rendered so scoring stays fast!
        b_rot, rel_dx, rel_dy, gap_before, gap_after, gap_p75_after = _zipper_align_and_close_seam(
            rgba_a,
            b_rot,
            rel_dx,
            rel_dy,
        )
        metrics["gap_before_px"] = gap_before
        metrics["gap_after_px"] = gap_after
        metrics["gap_p75_px"] = gap_p75_after

    merged: np.ndarray | None = None
    if render_composite:
        merged = _merge_two_composites(
            rgba_a,
            b_rot,
            rel_dx,
            rel_dy,
            equalize_exposure=equalize_exposure,
            feather_radius_px=2.5,
            bridge_micro_gaps_px=6,
        )

    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    raw_ang = float(metrics.get("angle_deg", 0.0))
    total_ang = ((raw_ang + (180.0 if flipped else 0.0) + 180.0) % 360.0) - 180.0
    if total_ang <= -180.0:
        total_ang += 360.0

    gap_closed = max(0.0, gap_before - gap_after)
    return PairJoinResult(
        matched=True,
        score=round(score, 2),
        confidence=_score_to_confidence(score, metrics),
        angle_applied_deg=round(total_ang, 2),
        b_flipped_180=flipped,
        rel_dx=rel_dx,
        rel_dy=rel_dy,
        reason=_build_pair_reason(metrics, flipped, gap_closed),
        metrics={k: round(float(v), 3) for k, v in metrics.items()},
        merged_rgba=merged,
        processing_ms=round(elapsed_ms, 1),
    )
