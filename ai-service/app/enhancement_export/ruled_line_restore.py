"""Offline OpenCV ruled-line and paper-grain restoration strictly inside gap masks."""

from __future__ import annotations

import math

import cv2
import numpy as np

from app.rendering.contour_align import _detect_dominant_ruled_lines


def _sample_line_color_bgr(bgr: np.ndarray, line_mask: np.ndarray) -> np.ndarray:
    """Estimate natural ruled-line color (BGR) from genuine detected lines inside intact paper."""
    if int(np.count_nonzero(line_mask)) < 20:
        return np.array([175.0, 178.0, 182.0], dtype=np.float32)
    pixels = bgr[line_mask].astype(np.float32)
    # Use upper-middle luminance band so dark ink crossing a ruled line doesn't bias line color too dark
    lum = 0.114 * pixels[:, 0] + 0.587 * pixels[:, 1] + 0.299 * pixels[:, 2]
    lo, hi = float(np.percentile(lum, 30.0)), float(np.percentile(lum, 80.0))
    kept = pixels[(lum >= lo) & (lum <= hi)]
    if len(kept) < 10:
        kept = pixels
    return np.median(kept, axis=0).astype(np.float32)


def _sample_paper_grain_std(bgr: np.ndarray, fg_mask: np.ndarray, line_mask: np.ndarray) -> float:
    """Estimate subtle local high-frequency paper grain standard deviation from clean paper areas."""
    paper = fg_mask & (~line_mask)
    if int(np.count_nonzero(paper)) < 120:
        return 1.5
    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY).astype(np.float32)
    smooth = cv2.GaussianBlur(gray, (5, 5), 0)
    resid = gray - smooth
    vals = resid[paper]
    # Trim extreme ink outliers using interquartile range
    p25, p75 = float(np.percentile(vals, 25.0)), float(np.percentile(vals, 75.0))
    iqr_std = (p75 - p25) / 1.349
    return float(np.clip(iqr_std, 0.5, 5.5))


def _cluster_line_offsets(
    line_mask: np.ndarray,
    axis_deg: float,
    fg_mask: np.ndarray,
) -> list[tuple[float, np.ndarray]]:
    """Find distinct parallel ruled lines as (perp_offset, horizontal_or_axis_points_mask) pairs."""
    ys, xs = np.where(line_mask & fg_mask)
    if xs.size < 30:
        return []
    rad = math.radians(axis_deg)
    tx, ty = math.cos(rad), math.sin(rad)
    nx, ny = -ty, tx
    offs = xs * nx + ys * ny
    order = np.argsort(offs)
    offs_s = offs[order]
    xs_s, ys_s = xs[order], ys[order]

    # Group contiguous pixels within 6px perpendicular spacing into distinct ruled lines
    clusters: list[tuple[float, np.ndarray]] = []
    start = 0
    for i in range(1, len(offs_s)):
        if offs_s[i] - offs_s[i - 1] > 6.5:
            if i - start >= 20:
                mean_off = float(np.mean(offs_s[start:i]))
                pts = np.column_stack([xs_s[start:i], ys_s[start:i]])
                t_vals = pts[:, 0] * tx + pts[:, 1] * ty
                clusters.append((mean_off, t_vals))
            start = i
    if len(offs_s) - start >= 20:
        mean_off = float(np.mean(offs_s[start:]))
        pts = np.column_stack([xs_s[start:], ys_s[start:]])
        t_vals = pts[:, 0] * tx + pts[:, 1] * ty
        clusters.append((mean_off, t_vals))
    return clusters


def restore_ruled_lines_and_grain(
    fill_bgr: np.ndarray,
    fg_mask: np.ndarray,
    gap_mask: np.ndarray,
    *,
    restore_ruled_lines: bool = True,
    restore_paper_grain: bool = True,
    seed: int = 42,
) -> tuple[np.ndarray, int]:
    """Restore ruled lines and subtle paper grain strictly inside gap_mask pixels.

    Original foreground pixels (fg_mask == True) are guaranteed byte-for-byte unchanged.
    """
    out = fill_bgr.copy()
    gap_bool = gap_mask > 0
    if not np.any(gap_bool) or not np.any(fg_mask):
        return out, 0

    axis_deg: float | None = None
    line_mask = np.zeros(fg_mask.shape, dtype=bool)
    if restore_ruled_lines or restore_paper_grain:
        axis_deg, line_mask, _ = _detect_dominant_ruled_lines(fill_bgr, fg_mask)

    # 1. Add deterministic subtle paper grain strictly inside gap pixels before drawing ruled lines
    if restore_paper_grain:
        grain_std = _sample_paper_grain_std(fill_bgr, fg_mask, line_mask)
        rng = np.random.default_rng(seed)
        noise = rng.normal(0.0, grain_std * 0.85, size=gap_bool.shape).astype(np.float32)
        noisy = np.clip(out.astype(np.float32) + noise[:, :, None], 0.0, 255.0).astype(np.uint8)
        out[gap_bool] = noisy[gap_bool]

    restored_count = 0
    if not restore_ruled_lines or axis_deg is None or not np.any(line_mask):
        return out, 0

    # 2. Reconnect collinear ruled lines strictly across gap_mask pixels
    line_color = _sample_line_color_bgr(fill_bgr, line_mask)
    clusters = _cluster_line_offsets(line_mask, axis_deg, fg_mask)
    if not clusters:
        return out, 0

    h, w = fg_mask.shape
    rad = math.radians(axis_deg)
    tx, ty = math.cos(rad), math.sin(rad)
    nx, ny = -ty, tx
    overlay_alpha = np.zeros((h, w), dtype=np.float32)

    for mean_off, t_vals in clusters:
        if t_vals.size < 2:
            continue
        t_min, t_max = float(t_vals.min()), float(t_vals.max())
        # Bridge across gap spans bounded cleanly within this line's observed extent (+ small 24px margin)
        if t_max - t_min < 20.0:
            continue
        # Only draw on gap pixels within +-1.3px perpendicular of the ruled line and supported within 48px along tangent
        t_lo = max(t_min - 24.0, t_min)
        t_hi = min(t_max + 24.0, t_max)
        # Find local gap pixels near this infinite line quickly using a bounding box along the segment
        p_start = np.array([mean_off * nx + t_lo * tx, mean_off * ny + t_lo * ty])
        p_end = np.array([mean_off * nx + t_hi * tx, mean_off * ny + t_hi * ty])
        line_canvas = np.zeros((h, w), dtype=np.uint8)
        cv2.line(
            line_canvas,
            (int(round(p_start[0])), int(round(p_start[1]))),
            (int(round(p_end[0])), int(round(p_end[1]))),
            255,
            thickness=2,
            lineType=cv2.LINE_AA,
        )
        hit = (line_canvas > 0) & gap_bool
        if not np.any(hit):
            continue

        # Ensure every restored span bridges near real observations on both sides (avoid extending wildly)
        ys_h, xs_h = np.where(hit)
        t_hits = xs_h * tx + ys_h * ty
        # Count contiguous gap segments bridged along this line
        t_sorted = np.sort(t_vals)
        valid_mask = np.zeros(len(t_hits), dtype=bool)
        for idx_pt, th in enumerate(t_hits):
            left_idx = int(np.searchsorted(t_sorted, th, side="right")) - 1
            right_idx = left_idx + 1
            has_left = left_idx >= 0 and (th - t_sorted[left_idx]) <= 120.0
            has_right = right_idx < len(t_sorted) and (t_sorted[right_idx] - th) <= 120.0
            if has_left and has_right:
                valid_mask[idx_pt] = True

        if not np.any(valid_mask):
            continue

        ys_v = ys_h[valid_mask]
        xs_v = xs_h[valid_mask]
        # Blend soft anti-aliased ruled-line stroke onto overlay
        strength = (line_canvas[ys_v, xs_v].astype(np.float32) / 255.0) * 0.72
        overlay_alpha[ys_v, xs_v] = np.maximum(overlay_alpha[ys_v, xs_v], strength)

        # Count distinct bridged gap components along this line
        bridge_u8 = np.zeros((h, w), dtype=np.uint8)
        bridge_u8[ys_v, xs_v] = 255
        n_comp, _ = cv2.connectedComponents(bridge_u8)
        restored_count += max(0, n_comp - 1)

    draw = (overlay_alpha > 0.01) & gap_bool
    if np.any(draw):
        a = overlay_alpha[draw, None]
        blended = out[draw].astype(np.float32) * (1.0 - a) + line_color[None, :] * a
        out[draw] = np.clip(blended, 0.0, 255.0).astype(np.uint8)

    # Strict safety guarantee: restore exact input values outside gap_mask
    out[~gap_bool] = fill_bgr[~gap_bool]
    return out, restored_count
