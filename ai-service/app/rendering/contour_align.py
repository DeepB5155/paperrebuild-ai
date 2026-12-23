"""Whole-contour FFT cross-correlation, ruled-line phase alignment, and dense seam refinement."""

from __future__ import annotations

import math
from dataclasses import dataclass

import cv2
import numpy as np


@dataclass(frozen=True)
class SurfaceFeatures:
    """Extracted structural line, stroke, and torn-vs-outer-border masks for one fragment/composite."""

    fg_mask: np.ndarray  # bool (H, W)
    stroke_mask: np.ndarray  # bool (H, W) dark ink/text strokes away from outer bevel
    line_mask: np.ndarray  # bool (H, W) dominant parallel ruled/table lines
    line_axis_deg: float | None  # dominant angle in [0, 180), None if no strong parallel grid
    line_spacing_px: float | None  # median spacing between parallel ruled lines (px)
    rim_mask: np.ndarray  # bool (H, W) thin foreground border
    torn_rim_mask: np.ndarray  # bool (H, W) angled/jagged/concave internal tear rims
    straight_outer_rim_mask: np.ndarray  # bool (H, W) straight outer sheet borders
    fg_area: int


def _wrap_axis_180(deg: float) -> float:
    return float(deg % 180.0)


def _axis_diff_180(a: float, b: float) -> float:
    d = abs((a - b) % 180.0)
    return min(d, 180.0 - d)


def _next_fast_len(n: int) -> int:
    """Round up to a smooth power-of-2/3/5 size for fast NumPy FFT."""
    val = 1
    while val < n:
        val *= 2
    return val


def _detect_dominant_ruled_lines(
    bgr: np.ndarray,
    fg_mask: np.ndarray,
) -> tuple[float | None, np.ndarray, float | None]:
    """Detect dominant parallel ruled/table line axis, binary line map, and median spacing."""
    h, w = fg_mask.shape
    empty = np.zeros((h, w), dtype=bool)
    if int(np.count_nonzero(fg_mask)) < 400 or min(h, w) < 24:
        return None, empty, None

    dist = cv2.distanceTransform(fg_mask.astype(np.uint8), cv2.DIST_L2, 5)
    interior = fg_mask & (dist >= 3.5)
    if int(np.count_nonzero(interior)) < 250:
        return None, empty, None

    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY).astype(np.float32)
    # Local vertical/general high-pass catches faint notebook ruled lines cleanly
    blur = cv2.GaussianBlur(gray, (0, 0), sigmaX=7.0, sigmaY=7.0)
    dark_resp = np.clip(blur - gray, 0.0, 255.0)
    edges = np.where(interior & (dark_resp > 8.5), np.uint8(255), np.uint8(0))

    min_len = max(24.0, float(min(h, w)) * 0.20)
    segs = cv2.HoughLinesP(
        edges,
        rho=1.0,
        theta=np.pi / 360.0,
        threshold=max(20, int(min_len * 0.65)),
        minLineLength=min_len,
        maxLineGap=max(6.0, float(min(h, w)) * 0.06),
    )
    if segs is None or len(segs) < 2:
        return None, empty, None

    # Length-weighted angle histogram (0.5-deg smooth voting) to reject diagonal X cross-outs
    hist = np.zeros(180, dtype=np.float64)
    parsed: list[tuple[float, float, float, float, float, float]] = []
    for raw in segs[:, 0]:
        x1, y1, x2, y2 = (float(raw[0]), float(raw[1]), float(raw[2]), float(raw[3]))
        ln = math.hypot(x2 - x1, y2 - y1)
        if ln < min_len * 0.85:
            continue
        ang = _wrap_axis_180(math.degrees(math.atan2(y2 - y1, x2 - x1)))
        parsed.append((x1, y1, x2, y2, ln, ang))
        b = int(round(ang)) % 180
        for off, wt in ((-2, 0.25), (-1, 0.65), (0, 1.0), (1, 0.65), (2, 0.25)):
            hist[(b + off) % 180] += ln * wt

    if not parsed or float(hist.max()) < min_len * 1.8:
        return None, empty, None

    peak_bin = int(np.argmax(hist))
    aligned = [p for p in parsed if _axis_diff_180(p[5], float(peak_bin)) <= 4.5]
    if len(aligned) < 2:
        return None, empty, None

    total_aligned_len = sum(p[4] for p in aligned)
    total_all_len = sum(p[4] for p in parsed)
    # Require dominant axis to hold a meaningful share of long line length
    if total_aligned_len < max(min_len * 1.8, 0.35 * total_all_len):
        return None, empty, None

    # Refine axis angle using circular weighted mean (doubled angle for 180-deg symmetry)
    sin2 = sum(p[4] * math.sin(math.radians(2.0 * p[5])) for p in aligned)
    cos2 = sum(p[4] * math.cos(math.radians(2.0 * p[5])) for p in aligned)
    axis_deg = _wrap_axis_180(0.5 * math.degrees(math.atan2(sin2, cos2)))

    line_u8 = np.zeros((h, w), dtype=np.uint8)
    nx = -math.sin(math.radians(axis_deg))
    ny = math.cos(math.radians(axis_deg))
    projs: list[float] = []
    for x1, y1, x2, y2, ln, ang in aligned:
        if _axis_diff_180(ang, axis_deg) <= 4.0:
            cv2.line(line_u8, (int(round(x1)), int(round(y1))), (int(round(x2)), int(round(y2))), 255, thickness=2)
            projs.append(0.5 * (x1 + x2) * nx + 0.5 * (y1 + y2) * ny)

    line_mask = (line_u8 > 0) & interior

    # Merge nearly duplicate line detections to estimate ruled-line spacing cleanly
    spacing: float | None = None
    if len(projs) >= 3:
        projs.sort()
        clusters: list[float] = []
        grp: list[float] = [projs[0]]
        for p in projs[1:]:
            if p - grp[-1] <= 7.0:
                grp.append(p)
            else:
                clusters.append(float(np.mean(grp)))
                grp = [p]
        clusters.append(float(np.mean(grp)))
        if len(clusters) >= 3:
            diffs = [clusters[i + 1] - clusters[i] for i in range(len(clusters) - 1) if 10.0 <= (clusters[i + 1] - clusters[i]) <= 120.0]
            if diffs:
                spacing = float(np.median(diffs))

    return axis_deg, line_mask, spacing


def _classify_rim_segments(fg_mask: np.ndarray, line_axis_deg: float | None) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Separate boundary pixels into torn seams vs straight outer sheet margins."""
    h, w = fg_mask.shape
    rim_k = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
    eroded = cv2.erode(fg_mask.astype(np.uint8), rim_k, iterations=1) > 0
    rim = fg_mask & (~eroded)

    contours, _ = cv2.findContours(fg_mask.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    if not contours:
        return rim, rim.copy(), np.zeros((h, w), dtype=bool)

    largest = max(contours, key=cv2.contourArea)
    pts = largest[:, 0, :].astype(np.float64)
    n = len(pts)
    if n < 30:
        return rim, rim.copy(), np.zeros((h, w), dtype=bool)

    # Reference sheet axes: aligned with ruled lines if present, else cardinal 0/90
    ref_h = line_axis_deg if line_axis_deg is not None else 0.0
    ref_v = _wrap_axis_180(ref_h + 90.0)

    # Sliding window chord roughness + angle check along perimeter classifies each boundary point
    win = max(6, min(14, n // 30))
    torn_u8 = np.zeros((h, w), dtype=np.uint8)
    outer_u8 = np.zeros((h, w), dtype=np.uint8)

    # Also mark pixels near deep convex-hull concavities as unconditionally torn
    hull_mask = np.zeros((h, w), dtype=np.uint8)
    cv2.drawContours(hull_mask, [cv2.convexHull(largest)], -1, 255, thickness=-1)
    concavities = ((hull_mask > 127) & (~fg_mask)).astype(np.uint8) * 255
    deep_concav = cv2.morphologyEx(concavities, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7))) > 127
    near_concav = cv2.dilate(deep_concav.astype(np.uint8), cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9)), iterations=1) > 0

    for i in range(n):
        p0 = pts[(i - win) % n]
        p1 = pts[(i + win) % n]
        px, py = int(pts[i, 0]), int(pts[i, 1])
        if px < 0 or py < 0 or px >= w or py >= h:
            continue
        if near_concav[py, px]:
            torn_u8[py, px] = 255
            continue

        chord = p1 - p0
        clen = float(math.hypot(chord[0], chord[1]))
        if clen < 2.0:
            torn_u8[py, px] = 255
            continue

        ang = _wrap_axis_180(math.degrees(math.atan2(chord[1], chord[0])))
        # Distance from midpoint of chord (local deviation / jaggedness)
        nx, ny = -chord[1] / clen, chord[0] / clen
        dev = abs((pts[i, 0] - p0[0]) * nx + (pts[i, 1] - p0[1]) * ny)

        # True straight outer sheet margins are smooth AND closely parallel to the ruled/sheet axes
        axis_aligned = (_axis_diff_180(ang, ref_h) <= 7.5) or (_axis_diff_180(ang, ref_v) <= 7.5)
        if axis_aligned and dev <= 2.2:
            # Verify larger neighborhood straightness so a gently curved tear isn't mislabeled outer
            p0w = pts[(i - win * 2) % n]
            p1w = pts[(i + win * 2) % n]
            cw = p1w - p0w
            cw_len = float(math.hypot(cw[0], cw[1]))
            ang_w = _wrap_axis_180(math.degrees(math.atan2(cw[1], cw[0]))) if cw_len > 2.0 else ang
            dev_w = abs((pts[i, 0] - p0w[0]) * (-cw[1] / max(cw_len, 1.0)) + (pts[i, 1] - p0w[1]) * (cw[0] / max(cw_len, 1.0)))
            wide_aligned = (_axis_diff_180(ang_w, ref_h) <= 8.0) or (_axis_diff_180(ang_w, ref_v) <= 8.0)
            if wide_aligned and dev_w <= 3.5:
                outer_u8[py, px] = 255
                continue
        torn_u8[py, px] = 255

    # Thicken rim masks slightly for robust matching
    k3 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
    torn_mask = (cv2.dilate(torn_u8, k3, iterations=1) > 0) & rim
    outer_mask = (cv2.dilate(outer_u8, k3, iterations=1) > 0) & rim & (~torn_mask)
    return rim, torn_mask, outer_mask


def extract_surface_features(bgr: np.ndarray, fg_mask: np.ndarray) -> SurfaceFeatures:
    """Extract ruled lines, ink strokes, and torn vs straight outer border masks."""
    dist = cv2.distanceTransform(fg_mask.astype(np.uint8), cv2.DIST_L2, 5)
    interior = fg_mask & (dist >= 3.0)
    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY).astype(np.float32)
    med = cv2.medianBlur(gray.astype(np.uint8), 21).astype(np.float32)
    stroke_mask = interior & ((med - gray) > 14.0)

    line_axis_deg, line_mask, spacing = _detect_dominant_ruled_lines(bgr, fg_mask)
    rim_mask, torn_mask, outer_mask = _classify_rim_segments(fg_mask, line_axis_deg)
    return SurfaceFeatures(
        fg_mask=fg_mask,
        stroke_mask=stroke_mask,
        line_mask=line_mask,
        line_axis_deg=line_axis_deg,
        line_spacing_px=spacing,
        rim_mask=rim_mask,
        torn_rim_mask=torn_mask,
        straight_outer_rim_mask=outer_mask,
        fg_area=max(1, int(np.count_nonzero(fg_mask))),
    )


def _extend_line_mask_along_axis(line_mask: np.ndarray, axis_deg: float | None, length_px: int, thickness_px: int = 3) -> np.ndarray:
    """Dilate ruled lines primarily along their tangent axis so seams bridge gaps without vertical slop."""
    if not np.any(line_mask):
        return line_mask
    if axis_deg is None:
        k = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (max(3, length_px | 1), max(3, length_px | 1)))
        return cv2.dilate(line_mask.astype(np.uint8), k, iterations=1) > 0
    k_sz = max(5, length_px | 1)
    kernel = np.zeros((k_sz, k_sz), dtype=np.uint8)
    c = k_sz // 2
    half = max(1, (k_sz - 1) // 2)
    rad = math.radians(axis_deg)
    dx = int(round(math.cos(rad) * half))
    dy = int(round(math.sin(rad) * half))
    cv2.line(kernel, (c - dx, c - dy), (c + dx, c + dy), 1, thickness=max(1, thickness_px))
    return cv2.dilate(line_mask.astype(np.uint8), kernel, iterations=1) > 0


def _fft_xcorr(a: np.ndarray, b: np.ndarray, fh: int, fw: int) -> np.ndarray:
    """Compute exact non-circular cross-correlation sum_{v,u} a[y+v, x+u] * b[v, u]."""
    fa = np.fft.rfft2(a, s=(fh, fw))
    fb = np.fft.rfft2(b, s=(fh, fw))
    return np.fft.irfft2(fa * np.conj(fb), s=(fh, fw))


def _fft_xcorr_pre(fa: np.ndarray, b: np.ndarray, fh: int, fw: int) -> np.ndarray:
    """Cross-correlation reusing precomputed FFT of padded canvas A."""
    fb = np.fft.rfft2(b, s=(fh, fw))
    return np.fft.irfft2(fa * np.conj(fb), s=(fh, fw))


def _pick_diverse_peaks(
    score_map: np.ndarray,
    top_k: int,
    min_sep_px: int,
) -> list[tuple[float, int, int]]:
    """Select top-K spatially separated local maxima from a 2D score array."""
    work = score_map.copy()
    peaks: list[tuple[float, int, int]] = []
    h, w = work.shape
    for _ in range(top_k):
        flat_idx = int(np.argmax(work))
        val = float(work.flat[flat_idx])
        if val <= -1e17:
            break
        py, px = divmod(flat_idx, w)
        peaks.append((val, px, py))
        y0, y1 = max(0, py - min_sep_px), min(h, py + min_sep_px + 1)
        x0, x1 = max(0, px - min_sep_px), min(w, px + min_sep_px + 1)
        work[y0:y1, x0:x1] = -1e18
    return peaks


def compute_angle_candidates(
    base_orient_deg: float | None,
    part_orient_deg: float | None,
    base_line_axis_deg: float | None,
    part_line_axis_deg: float | None,
    orient_prealigned: bool,
) -> list[float]:
    """Determine physically admissible rotation angles aligning OCR and/or ruled-line axes."""
    if orient_prealigned:
        center = 0.0
        if base_line_axis_deg is not None and part_line_axis_deg is not None:
            # Snap fine center directly onto ruled-line parallelism when within +-10 deg
            diff = ((base_line_axis_deg - part_line_axis_deg) + 90.0) % 180.0 - 90.0
            if abs(diff) <= 10.0:
                center = diff
        return [center + d for d in (-4.0, -2.0, 0.0, 2.0, 4.0)]

    if base_orient_deg is not None and part_orient_deg is not None:
        base_rot = float(base_orient_deg) - float(part_orient_deg)
        if base_line_axis_deg is not None and part_line_axis_deg is not None:
            diff = ((base_line_axis_deg - (part_line_axis_deg + base_rot)) + 90.0) % 180.0 - 90.0
            if abs(diff) <= 10.0:
                base_rot += diff
        return [base_rot + d for d in (-4.0, -2.0, 0.0, 2.0, 4.0)]

    # Blank fragment without OCR: lock strictly onto parallel ruled lines (0 or 180 deg, NEVER 90 sideways!)
    if base_line_axis_deg is not None and part_line_axis_deg is not None:
        d0 = ((base_line_axis_deg - part_line_axis_deg) + 90.0) % 180.0 - 90.0
        return [d0 + off + d for off in (0.0, 180.0) for d in (-2.5, 0.0, 2.5)]

    return [c + d for c in (0.0, 90.0, 180.0, 270.0) for d in (-3.0, 0.0, 3.0)]


def _rotate_rgba_and_crop(rgba: np.ndarray, angle_deg_cw: float) -> np.ndarray:
    """Rotate tight RGBA cutout clockwise by arbitrary degrees with expanded canvas."""
    if abs(angle_deg_cw) < 1e-3:
        return rgba
    h, w = rgba.shape[:2]
    cx, cy = w / 2.0, h / 2.0
    mat = cv2.getRotationMatrix2D((cx, cy), -angle_deg_cw, 1.0)
    cos_a, sin_a = abs(mat[0, 0]), abs(mat[0, 1])
    nw = max(1, int(math.ceil(h * sin_a + w * cos_a)))
    nh = max(1, int(math.ceil(h * cos_a + w * sin_a)))
    mat[0, 2] += nw / 2.0 - cx
    mat[1, 2] += nh / 2.0 - cy
    rgb = cv2.warpAffine(rgba[:, :, :3], mat, (nw, nh), flags=cv2.INTER_LINEAR, borderValue=(0, 0, 0))
    alpha = cv2.warpAffine(rgba[:, :, 3], mat, (nw, nh), flags=cv2.INTER_NEAREST, borderValue=0)
    ys, xs = np.where(alpha > 0)
    if xs.size == 0:
        return np.dstack([rgb, alpha])
    x0, y0 = max(0, int(xs.min()) - 2), max(0, int(ys.min()) - 2)
    x1, y1 = min(nw, int(xs.max()) + 3), min(nh, int(ys.max()) + 3)
    return np.dstack([rgb, alpha])[y0:y1, x0:x1].copy()


def _downscale_rgba(rgba: np.ndarray, scale: float) -> np.ndarray:
    if scale >= 0.99:
        return rgba
    h, w = rgba.shape[:2]
    nw = max(12, int(round(w * scale)))
    nh = max(12, int(round(h * scale)))
    out = cv2.resize(rgba, (nw, nh), interpolation=cv2.INTER_AREA)
    out[:, :, 3] = np.where(out[:, :, 3] > 127, np.uint8(255), np.uint8(0))
    return out


def _score_pose_fullres(
    *,
    b_feat: SurfaceFeatures,
    b_ring: np.ndarray,
    b_torn_ring: np.ndarray,
    b_outer_ring: np.ndarray,
    b_line_near: np.ndarray,
    b_stroke_near: np.ndarray,
    p_feat: SurfaceFeatures,
    p_line_seam: np.ndarray,
    p_stroke_seam: np.ndarray,
    b_pad: int,
    rel_dx: int,
    rel_dy: int,
    w1: int,
    h1: int,
    max_ov_ratio: float = 0.018,
    min_touch_px: int = 36,
) -> float | None:
    """Evaluate exact full-resolution tooth-to-tooth fit, ruled-line phase, stroke lock, and overlap."""
    ch, cw = b_feat.fg_mask.shape
    h2, w2 = p_feat.fg_mask.shape
    dx, dy = b_pad + rel_dx, b_pad + rel_dy
    y0, y1 = max(0, dy), min(ch, dy + h2)
    x0, x1 = max(0, dx), min(cw, dx + w2)
    if y1 <= y0 or x1 <= x0:
        return None
    sy0, sy1 = y0 - dy, y0 - dy + (y1 - y0)
    sx0, sx1 = x0 - dx, x0 - dx + (x1 - x0)

    sub_pm = p_feat.fg_mask[sy0:sy1, sx0:sx1]
    ov = int(np.count_nonzero(b_feat.fg_mask[y0:y1, x0:x1] & sub_pm))
    max_ov = max(12, int(max_ov_ratio * min(b_feat.fg_area, p_feat.fg_area)))
    if ov > max_ov:
        return None

    touch = int(np.count_nonzero(b_ring[y0:y1, x0:x1] & sub_pm))
    if touch < min_touch_px:
        return None

    sub_pt = p_feat.torn_rim_mask[sy0:sy1, sx0:sx1]
    sub_po = p_feat.straight_outer_rim_mask[sy0:sy1, sx0:sx1]
    torn_torn = int(np.count_nonzero(b_torn_ring[y0:y1, x0:x1] & sub_pt))
    torn_outer = int(np.count_nonzero(b_torn_ring[y0:y1, x0:x1] & sub_po)) + int(
        np.count_nonzero(b_outer_ring[y0:y1, x0:x1] & sub_pt)
    )
    outer_outer = int(np.count_nonzero(b_outer_ring[y0:y1, x0:x1] & sub_po))

    # Measure continuous ruled-line & handwriting/X-stroke hits crossing the seam
    line_hits = int(np.count_nonzero(b_line_near[y0:y1, x0:x1] & p_line_seam[sy0:sy1, sx0:sx1]))
    stroke_hits = int(np.count_nonzero(b_stroke_near[y0:y1, x0:x1] & p_stroke_seam[sy0:sy1, sx0:sx1]))

    # Penalize large trapped gap pockets directly between touching regions
    bx0, by0 = min(b_pad, dx), min(b_pad, dy)
    bx1, by1 = max(b_pad + w1, dx + w2), max(b_pad + h1, dy + h2)
    bw, bh = max(1, bx1 - bx0), max(1, by1 - by0)
    union_area = b_feat.fg_area + p_feat.fg_area - ov
    fill_ratio = float(union_area) / float(bw * bh)

    # Subtle outer-margin snap helps align parallel sheet edges when pieces share a row/column
    ov_x = max(0, min(b_pad + w1, dx + w2) - max(b_pad, dx))
    ov_y = max(0, min(b_pad + h1, dy + h2) - max(b_pad, dy))
    if ov_x >= 0.50 * min(w1, w2):
        margin_align = -min(abs(dx - b_pad), abs((dx + w2) - (b_pad + w1)))
    elif ov_y >= 0.50 * min(h1, h2):
        margin_align = -min(abs(dy - b_pad), abs((dy + h2) - (b_pad + h1)))
    else:
        margin_align = -0.5 * (
            min(abs(dx - b_pad), abs((dx + w2) - (b_pad + w1)))
            + min(abs(dy - b_pad), abs((dy + h2) - (b_pad + h1)))
        )

    # Compute local seam-gap ratio: how tightly the contact bbox is filled with paper (kills bad V-gaps)
    sub_b = b_feat.fg_mask[y0:y1, x0:x1]
    contact_mask = (b_ring[y0:y1, x0:x1] & sub_pm)
    cy_l, cx_l = np.where(contact_mask)
    pocket_penalty = 0.0
    if cx_l.size > 0:
        px0, px1 = max(0, int(cx_l.min()) - 8), min(sub_b.shape[1], int(cx_l.max()) + 9)
        py0, py1 = max(0, int(cy_l.min()) - 8), min(sub_b.shape[0], int(cy_l.max()) + 9)
        # Check empty pixels along the vertical/horizontal span separating the two halves
        pair_union = (sub_b[py0:py1, px0:px1] | sub_pm[py0:py1, px0:px1]).astype(np.uint8)
        closed_p = cv2.morphologyEx(pair_union * 255, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (21, 21))) > 127
        pocket_px = int(np.count_nonzero(closed_p & (~(pair_union > 0))))
        pocket_penalty = float(pocket_px) * 0.55

    # Reward exact ruled-line phase continuity across the seam
    sc = (
        float(torn_torn) * 6.5
        + float(touch) * 1.1
        - float(torn_outer) * 2.8
        - float(outer_outer) * 0.8
        - float(ov) * 7.5
        - pocket_penalty
        + float(line_hits) * 16.0
        + float(stroke_hits) * 14.0
        + fill_ratio * 320.0
        + float(margin_align) * 0.45
    )
    return float(sc)


def extract_line_phase_offsets(line_mask: np.ndarray, axis_deg: float | None) -> np.ndarray:
    """Return clustered perpendicular offsets (px) for parallel ruled lines."""
    if axis_deg is None or not np.any(line_mask):
        return np.zeros((0,), dtype=np.float64)
    ys, xs = np.where(line_mask)
    if xs.size < 25:
        return np.zeros((0,), dtype=np.float64)
    rad = math.radians(axis_deg)
    nx, ny = -math.sin(rad), math.cos(rad)
    offs = np.sort(xs.astype(np.float64) * nx + ys.astype(np.float64) * ny)
    clusters: list[float] = []
    start = 0
    for i in range(1, len(offs)):
        if offs[i] - offs[i - 1] > 6.5:
            if i - start >= 20:
                clusters.append(float(np.mean(offs[start:i])))
            start = i
    if len(offs) - start >= 20:
        clusters.append(float(np.mean(offs[start:])))
    return np.asarray(clusters, dtype=np.float64)


def compute_ruled_line_phase_score(
    base_offsets: np.ndarray,
    part_offsets: np.ndarray,
    spacing_px: float | None,
    axis_deg: float | None,
    rel_dx: int,
    rel_dy: int,
) -> float:
    """Return [-1..+1] indicating whether ruled lines align in phase modulo spacing across a gap."""
    if (
        spacing_px is None
        or spacing_px < 10.0
        or axis_deg is None
        or base_offsets.size < 2
        or part_offsets.size < 2
    ):
        return 0.0
    rad = math.radians(axis_deg)
    shift_n = float(rel_dx) * (-math.sin(rad)) + float(rel_dy) * math.cos(rad)
    shifted_p = part_offsets + shift_n
    # Compare circular phase mean of (line_offset mod spacing)
    ang_b = (2.0 * math.pi * base_offsets) / spacing_px
    ang_p = (2.0 * math.pi * shifted_p) / spacing_px
    pb = math.atan2(float(np.mean(np.sin(ang_b))), float(np.mean(np.cos(ang_b))))
    pp = math.atan2(float(np.mean(np.sin(ang_p))), float(np.mean(np.cos(ang_p))))
    return float(math.cos(pb - pp))


def compute_seam_paper_tone_score(
    base_bgr: np.ndarray,
    base_fg: np.ndarray,
    part_bgr: np.ndarray,
    part_fg: np.ndarray,
    rel_dx: int,
    rel_dy: int,
    band_px: int = 16,
) -> float:
    """Compare LAB paper backdrop tone & subtle grain strictly along the contacting seam strips."""
    if not np.any(base_fg) or not np.any(part_fg):
        return 0.0
    h1, w1 = base_fg.shape
    h2, w2 = part_fg.shape
    pad = max(band_px + 4, 20)
    min_x, min_y = min(0, rel_dx) - pad, min(0, rel_dy) - pad
    max_x, max_y = max(w1, rel_dx + w2) + pad, max(h1, rel_dy + h2) + pad
    cw, ch = max_x - min_x, max_y - min_y
    if cw <= 0 or ch <= 0:
        return 0.0

    bx0, by0 = -min_x, -min_y
    px0, py0 = rel_dx - min_x, rel_dy - min_y
    k = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (band_px * 2 + 1, band_px * 2 + 1))

    m1 = np.zeros((ch, cw), dtype=np.uint8)
    m1[by0 : by0 + h1, bx0 : bx0 + w1] = base_fg.astype(np.uint8)
    m2 = np.zeros((ch, cw), dtype=np.uint8)
    m2[py0 : py0 + h2, px0 : px0 + w2] = part_fg.astype(np.uint8)

    band1 = (cv2.dilate(m2, k, iterations=1) > 0) & (m1 > 0)
    band2 = (cv2.dilate(m1, k, iterations=1) > 0) & (m2 > 0)
    b1_local = band1[by0 : by0 + h1, bx0 : bx0 + w1]
    b2_local = band2[py0 : py0 + h2, px0 : px0 + w2]
    if int(np.count_nonzero(b1_local)) < 40 or int(np.count_nonzero(b2_local)) < 40:
        return 0.0

    lab1 = cv2.cvtColor(base_bgr, cv2.COLOR_BGR2LAB)[b1_local].astype(np.float32)
    lab2 = cv2.cvtColor(part_bgr, cv2.COLOR_BGR2LAB)[b2_local].astype(np.float32)
    # Keep brightest 55% (paper tone, excluding dark ink strokes)
    p1 = lab1[lab1[:, 0] >= float(np.percentile(lab1[:, 0], 45.0))]
    p2 = lab2[lab2[:, 0] >= float(np.percentile(lab2[:, 0], 45.0))]
    if len(p1) < 15 or len(p2) < 15:
        p1, p2 = lab1, lab2
    med1, med2 = np.median(p1, axis=0), np.median(p2, axis=0)
    # Delta-E weighted slightly heavier on chroma (a, b) so shadows don't fool stock matching
    d_l = abs(float(med1[0] - med2[0])) * 0.45
    d_c = float(math.hypot(float(med1[1] - med2[1]), float(med1[2] - med2[2]))) * 1.4
    delta = d_l + d_c
    # Map delta ~ 0 -> +1.0, delta ~ 18 -> 0.0, delta >= 36 -> -1.0
    return float(max(-1.0, min(1.0, 1.0 - (delta / 18.0))))


def find_best_attachment_fft_icp(
    base_rgba: np.ndarray,
    part_rgba: np.ndarray,
    orient_prealigned: bool,
    base_orient_deg: float | None = None,
    part_orient_deg: float | None = None,
    *,
    max_ov_ratio: float = 0.018,
) -> tuple[np.ndarray, int, int, float, dict[str, float]] | None:
    """Exhaustively match part onto base using FFT cross-correlation + top-K full-res ICP polish."""
    h1, w1 = base_rgba.shape[:2]
    h2_raw, w2_raw = part_rgba.shape[:2]
    base_mask = base_rgba[:, :, 3] > 0
    part_mask = part_rgba[:, :, 3] > 0
    if not np.any(base_mask) or not np.any(part_mask):
        return None

    base_bgr = cv2.cvtColor(base_rgba[:, :, :3], cv2.COLOR_RGB2BGR)
    part_bgr = cv2.cvtColor(part_rgba[:, :, :3], cv2.COLOR_RGB2BGR)
    base_feat_full = extract_surface_features(base_bgr, base_mask)
    part_feat_raw = extract_surface_features(part_bgr, part_mask)

    ang_list = compute_angle_candidates(
        base_orient_deg,
        part_orient_deg,
        base_feat_full.line_axis_deg,
        part_feat_raw.line_axis_deg,
        orient_prealigned,
    )

    # Downscale to ~0.48 (max dim <= 340px) for fast exhaustive FFT cross-correlation at ~2px step
    work_scale = min(0.55, 320.0 / float(max(h1, w1, h2_raw, w2_raw)))
    if work_scale >= 0.45:
        work_scale = min(work_scale, 0.50)
    b_small = _downscale_rgba(base_rgba, work_scale)
    hs, ws = b_small.shape[:2]
    b_sm_bgr = cv2.cvtColor(b_small[:, :, :3], cv2.COLOR_RGB2BGR)
    b_sm_feat = extract_surface_features(b_sm_bgr, b_small[:, :, 3] > 0)

    k5 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))
    k13 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (13, 13))

    b_sm_ring = (cv2.dilate(b_sm_feat.fg_mask.astype(np.uint8), k5, iterations=1) > 0) & (~b_sm_feat.fg_mask)
    b_sm_torn_ring = (cv2.dilate(b_sm_feat.torn_rim_mask.astype(np.uint8), k5, iterations=1) > 0) & (~b_sm_feat.fg_mask)
    b_sm_outer_ring = (cv2.dilate(b_sm_feat.straight_outer_rim_mask.astype(np.uint8), k5, iterations=1) > 0) & (~b_sm_feat.fg_mask)
    # Bridge interior lines/strokes past the 3.5px rim margin along line tangent so aligned rows fire cleanly
    b_sm_line_near = _extend_line_mask_along_axis(b_sm_feat.line_mask, b_sm_feat.line_axis_deg, length_px=15, thickness_px=5) & (~b_sm_feat.fg_mask)
    b_sm_stroke_near = (cv2.dilate(b_sm_feat.stroke_mask.astype(np.uint8), k13, iterations=1) > 0) & (~b_sm_feat.fg_mask)

    coarse_candidates: list[tuple[float, float, int, int]] = []  # (score, ang, rel_dx_full, rel_dy_full)
    min_touch_s = max(10, int(round(36 * work_scale)))
    max_ov_s_ratio = max(0.025, max_ov_ratio + 0.015)

    for ang in ang_list:
        p_rot_full = _rotate_rgba_and_crop(part_rgba, ang)
        p_sm = _downscale_rgba(p_rot_full, work_scale)
        hp, wp = p_sm.shape[:2]
        p_sm_bgr = cv2.cvtColor(p_sm[:, :, :3], cv2.COLOR_RGB2BGR)
        p_sm_feat = extract_surface_features(p_sm_bgr, p_sm[:, :, 3] > 0)

        # Reject severely mismatched ruled-line axes immediately
        if b_sm_feat.line_axis_deg is not None and p_sm_feat.line_axis_deg is not None:
            if _axis_diff_180(b_sm_feat.line_axis_deg, p_sm_feat.line_axis_deg) > 6.5:
                continue

        # Pad base masks to prevent circular wrap-around
        fh = _next_fast_len(hs + 2 * hp + 4)
        fw = _next_fast_len(ws + 2 * wp + 4)
        oy, ox = hp, wp

        def _pad(m: np.ndarray) -> np.ndarray:
            out = np.zeros((fh, fw), dtype=np.float32)
            out[oy : oy + hs, ox : ox + ws] = m.astype(np.float32)
            return out

        pm_f = p_sm_feat.fg_mask.astype(np.float32)
        pt_f = p_sm_feat.torn_rim_mask.astype(np.float32)
        po_f = p_sm_feat.straight_outer_rim_mask.astype(np.float32)

        # Restrict stroke/line correlation to boundary band so interior ink doesn't inflate overlap scores
        seam_band = cv2.dilate(p_sm_feat.rim_mask.astype(np.uint8), k13, iterations=1) > 0
        pl_f = (p_sm_feat.line_mask & seam_band).astype(np.float32)
        ps_f = (p_sm_feat.stroke_mask & seam_band).astype(np.float32)

        ov_map = _fft_xcorr(_pad(b_sm_feat.fg_mask), pm_f, fh, fw)
        touch_map = _fft_xcorr(_pad(b_sm_ring), pm_f, fh, fw)
        tt_map = _fft_xcorr(_pad(b_sm_torn_ring), pt_f, fh, fw)
        to_map = _fft_xcorr(_pad(b_sm_torn_ring), po_f, fh, fw) + _fft_xcorr(_pad(b_sm_outer_ring), pt_f, fh, fw)
        oo_map = _fft_xcorr(_pad(b_sm_outer_ring), po_f, fh, fw)
        lh_map = _fft_xcorr(_pad(b_sm_line_near), pl_f, fh, fw) if np.any(pl_f > 0) and np.any(b_sm_line_near) else 0.0
        sh_map = _fft_xcorr(_pad(b_sm_stroke_near), ps_f, fh, fw) if np.any(ps_f > 0) and np.any(b_sm_stroke_near) else 0.0

        # Valid translation slice: rel_dy in [-hp+2, hs-2], rel_dx in [-wp+2, ws-2]
        y_end = min(fh, hs + hp)
        x_end = min(fw, ws + wp)
        ov_v = ov_map[:y_end, :x_end]
        tc_v = touch_map[:y_end, :x_end]
        max_ov_s = max(6.0, max_ov_s_ratio * float(min(b_sm_feat.fg_area, p_sm_feat.fg_area)))
        valid = (ov_v <= max_ov_s) & (tc_v >= float(min_touch_s))
        if not np.any(valid):
            continue

        sc_map = np.full((y_end, x_end), -1e18, dtype=np.float32)
        sc_map[valid] = (
            tt_map[:y_end, :x_end][valid] * 6.5
            + tc_v[valid] * 1.1
            - to_map[:y_end, :x_end][valid] * 2.8
            - oo_map[:y_end, :x_end][valid] * 0.8
            - ov_v[valid] * 7.5
            + (lh_map[:y_end, :x_end][valid] * 16.0 if isinstance(lh_map, np.ndarray) else 0.0)
            + (sh_map[:y_end, :x_end][valid] * 14.0 if isinstance(sh_map, np.ndarray) else 0.0)
        )

        # Penalize placements that explode bounding-box area far beyond actual union area
        peaks = _pick_diverse_peaks(sc_map, top_k=3, min_sep_px=max(10, int(round(20 * work_scale))))
        for p_val, px, py in peaks:
            rel_dx_s = px - ox
            rel_dy_s = py - oy
            bx0, by0 = min(0, rel_dx_s), min(0, rel_dy_s)
            bx1, by1 = max(ws, rel_dx_s + wp), max(hs, rel_dy_s + hp)
            fill = float(b_sm_feat.fg_area + p_sm_feat.fg_area) / float(max(1, (bx1 - bx0) * (by1 - by0)))
            adj_val = float(p_val) / max(work_scale, 0.25) + fill * 320.0
            coarse_candidates.append(
                (adj_val, ang, int(round(rel_dx_s / work_scale)), int(round(rel_dy_s / work_scale)))
            )

    if not coarse_candidates:
        return None

    # Deduplicate spatially close coarse poses across adjacent angles, keep top 4 distinct
    coarse_candidates.sort(key=lambda item: -item[0])
    shortlist: list[tuple[float, float, int, int]] = []
    for item in coarse_candidates:
        _, ang, dx, dy = item
        if any(abs(dx - s[2]) < 24 and abs(dy - s[3]) < 24 and abs(((ang - s[1] + 180.0) % 360.0) - 180.0) < 20.0 for s in shortlist):
            continue
        shortlist.append(item)
        if len(shortlist) >= 3:
            break

    # Build full-resolution padded base buffers once for exact ICP refinement on all shortlisted poses
    b_pad = max(h2_raw, w2_raw) + 48
    ch_f, cw_f = h1 + 2 * b_pad, w1 + 2 * b_pad

    def _pad_full(m: np.ndarray) -> np.ndarray:
        out = np.zeros((ch_f, cw_f), dtype=bool)
        out[b_pad : b_pad + h1, b_pad : b_pad + w1] = m
        return out

    kf5 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))
    kf21 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (21, 21))

    bf_fg = _pad_full(base_feat_full.fg_mask)
    bf_ring = (cv2.dilate(bf_fg.astype(np.uint8), kf5, iterations=1) > 0) & (~bf_fg)
    bf_torn = (cv2.dilate(_pad_full(base_feat_full.torn_rim_mask).astype(np.uint8), kf5, iterations=1) > 0) & (~bf_fg)
    bf_outer = (cv2.dilate(_pad_full(base_feat_full.straight_outer_rim_mask).astype(np.uint8), kf5, iterations=1) > 0) & (~bf_fg)
    # Extrapolate base ruled lines strictly along their axis past the seam gap to hit part interior lines cleanly
    bf_line_near = _extend_line_mask_along_axis(
        _pad_full(base_feat_full.line_mask), base_feat_full.line_axis_deg, length_px=29, thickness_px=5
    ) & (~bf_fg)
    bf_stroke_near = (cv2.dilate(_pad_full(base_feat_full.stroke_mask).astype(np.uint8), kf21, iterations=1) > 0) & (~bf_fg)

    bf_feat = SurfaceFeatures(
        fg_mask=bf_fg,
        stroke_mask=np.zeros((1, 1), dtype=bool),
        line_mask=np.zeros((1, 1), dtype=bool),
        line_axis_deg=base_feat_full.line_axis_deg,
        line_spacing_px=base_feat_full.line_spacing_px,
        rim_mask=np.zeros((1, 1), dtype=bool),
        torn_rim_mask=np.zeros((1, 1), dtype=bool),
        straight_outer_rim_mask=np.zeros((1, 1), dtype=bool),
        fg_area=base_feat_full.fg_area,
    )

    best_full: tuple[float, float, int, int, np.ndarray, SurfaceFeatures, np.ndarray, np.ndarray] | None = None
    for _, ang0, dx0, dy0 in shortlist:
        for da in (-1.2, 0.0, 1.2):
            ang = ang0 + da
            p_rot = _rotate_rgba_and_crop(part_rgba, ang)
            p_bgr = cv2.cvtColor(p_rot[:, :, :3], cv2.COLOR_RGB2BGR)
            p_feat = extract_surface_features(p_bgr, p_rot[:, :, 3] > 0)
            if bf_feat.line_axis_deg is not None and p_feat.line_axis_deg is not None:
                if _axis_diff_180(bf_feat.line_axis_deg, p_feat.line_axis_deg) > 5.5:
                    continue
            seam_band_f = cv2.dilate(p_feat.rim_mask.astype(np.uint8), kf21, iterations=1) > 0
            p_line_seam = p_feat.line_mask & seam_band_f
            p_stroke_seam = p_feat.stroke_mask & seam_band_f

            # Stride-3 search around projected FFT pose (fast + broad basin)
            for ddy in range(-9, 10, 3):
                for ddx in range(-9, 10, 3):
                    sc = _score_pose_fullres(
                        b_feat=bf_feat,
                        b_ring=bf_ring,
                        b_torn_ring=bf_torn,
                        b_outer_ring=bf_outer,
                        b_line_near=bf_line_near,
                        b_stroke_near=bf_stroke_near,
                        p_feat=p_feat,
                        p_line_seam=p_line_seam,
                        p_stroke_seam=p_stroke_seam,
                        b_pad=b_pad,
                        rel_dx=dx0 + ddx,
                        rel_dy=dy0 + ddy,
                        w1=w1,
                        h1=h1,
                        max_ov_ratio=max_ov_ratio,
                    )
                    if sc is not None and (best_full is None or sc > best_full[0]):
                        best_full = (sc, ang, dx0 + ddx, dy0 + ddy, p_rot, p_feat, p_line_seam, p_stroke_seam)

    if best_full is None:
        return None

    # Final sub-degree (+-0.6 deg) and 1-pixel precision polish around the global winner
    b_sc, b_ang, b_dx, b_dy, b_prot, b_pfeat, b_pls, b_pss = best_full
    for da in (-0.6, 0.6):
        ang = b_ang + da
        p_rot = _rotate_rgba_and_crop(part_rgba, ang)
        p_bgr = cv2.cvtColor(p_rot[:, :, :3], cv2.COLOR_RGB2BGR)
        p_feat = extract_surface_features(p_bgr, p_rot[:, :, 3] > 0)
        if bf_feat.line_axis_deg is not None and p_feat.line_axis_deg is not None:
            if _axis_diff_180(bf_feat.line_axis_deg, p_feat.line_axis_deg) > 5.5:
                continue
        seam_band_f = cv2.dilate(p_feat.rim_mask.astype(np.uint8), kf21, iterations=1) > 0
        p_ls = p_feat.line_mask & seam_band_f
        p_ss = p_feat.stroke_mask & seam_band_f
        for ddy in range(-2, 3, 2):
            for ddx in range(-2, 3, 2):
                sc = _score_pose_fullres(
                    b_feat=bf_feat,
                    b_ring=bf_ring,
                    b_torn_ring=bf_torn,
                    b_outer_ring=bf_outer,
                    b_line_near=bf_line_near,
                    b_stroke_near=bf_stroke_near,
                    p_feat=p_feat,
                    p_line_seam=p_ls,
                    p_stroke_seam=p_ss,
                    b_pad=b_pad,
                    rel_dx=b_dx + ddx,
                    rel_dy=b_dy + ddy,
                    w1=w1,
                    h1=h1,
                    max_ov_ratio=max_ov_ratio,
                )
                if sc is not None and sc > b_sc:
                    b_sc, b_ang, b_dx, b_dy = sc, ang, b_dx + ddx, b_dy + ddy
                    b_prot, b_pfeat, b_pls, b_pss = p_rot, p_feat, p_ls, p_ss

    for ddy in range(-3, 4):
        for ddx in range(-3, 4):
            if ddx == 0 and ddy == 0:
                continue
            sc = _score_pose_fullres(
                b_feat=bf_feat,
                b_ring=bf_ring,
                b_torn_ring=bf_torn,
                b_outer_ring=bf_outer,
                b_line_near=bf_line_near,
                b_stroke_near=bf_stroke_near,
                p_feat=b_pfeat,
                p_line_seam=b_pls,
                p_stroke_seam=b_pss,
                b_pad=b_pad,
                rel_dx=b_dx + ddx,
                rel_dy=b_dy + ddy,
                w1=w1,
                h1=h1,
                max_ov_ratio=max_ov_ratio,
            )
            if sc is not None and sc > b_sc:
                b_sc, b_dx, b_dy = sc, b_dx + ddx, b_dy + ddy

    # Extract diagnostic seam metrics + blank-scrap paper tone & ruled-line phase bonus for merge ranking
    dx_c, dy_c = b_pad + b_dx, b_pad + b_dy
    hp, wp = b_pfeat.fg_mask.shape
    y0, y1 = max(0, dy_c), min(ch_f, dy_c + hp)
    x0, x1 = max(0, dx_c), min(cw_f, dx_c + wp)
    sy0, sy1 = y0 - dy_c, y0 - dy_c + (y1 - y0)
    sx0, sx1 = x0 - dx_c, x0 - dx_c + (x1 - x0)
    sub_pm = b_pfeat.fg_mask[sy0:sy1, sx0:sx1]
    sub_pt = b_pfeat.torn_rim_mask[sy0:sy1, sx0:sx1]

    tone_score = compute_seam_paper_tone_score(
        base_bgr,
        base_feat_full.fg_mask,
        cv2.cvtColor(b_prot[:, :, :3], cv2.COLOR_RGB2BGR),
        b_pfeat.fg_mask,
        b_dx,
        b_dy,
    )
    phase_score = 0.0
    if (
        base_feat_full.line_axis_deg is not None
        and b_pfeat.line_axis_deg is not None
        and base_feat_full.line_spacing_px is not None
        and b_pfeat.line_spacing_px is not None
    ):
        sp_ratio = min(base_feat_full.line_spacing_px, b_pfeat.line_spacing_px) / max(
            base_feat_full.line_spacing_px, b_pfeat.line_spacing_px, 1.0
        )
        if sp_ratio >= 0.78:
            b_offs = extract_line_phase_offsets(base_feat_full.line_mask, base_feat_full.line_axis_deg)
            p_offs = extract_line_phase_offsets(b_pfeat.line_mask, base_feat_full.line_axis_deg)
            avg_sp = 0.5 * (base_feat_full.line_spacing_px + b_pfeat.line_spacing_px)
            phase_score = compute_ruled_line_phase_score(
                b_offs, p_offs, avg_sp, base_feat_full.line_axis_deg, b_dx, b_dy
            )

    final_score = float(b_sc) + tone_score * 55.0 + phase_score * 65.0
    metrics = {
        "score": final_score,
        "angle_deg": float(b_ang),
        "touch_px": float(int(np.count_nonzero(bf_ring[y0:y1, x0:x1] & sub_pm))),
        "torn_torn_px": float(int(np.count_nonzero(bf_torn[y0:y1, x0:x1] & sub_pt))),
        "line_hits": float(int(np.count_nonzero(bf_line_near[y0:y1, x0:x1] & b_pls[sy0:sy1, sx0:sx1]))),
        "stroke_hits": float(int(np.count_nonzero(bf_stroke_near[y0:y1, x0:x1] & b_pss[sy0:sy1, sx0:sx1]))),
        "overlap_px": float(int(np.count_nonzero(bf_fg[y0:y1, x0:x1] & sub_pm))),
        "tone_score": float(tone_score),
        "line_phase_score": float(phase_score),
    }
    return b_prot, b_dx, b_dy, final_score, metrics
