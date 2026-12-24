"""Seamless joint refinement, tone equalization, feather blending, and micro-gap bridging."""

from __future__ import annotations

import math
from dataclasses import dataclass

import cv2
import numpy as np


@dataclass
class SeamLayer:
    """Single warped fragment layer passed into seamless compositing."""

    fragment_id: str
    warped_bgr: np.ndarray
    fg_mask: np.ndarray  # bool (H, W)
    is_locked: bool


def _shift_layer(bgr: np.ndarray, mask_bool: np.ndarray, dx: int, dy: int) -> tuple[np.ndarray, np.ndarray]:
    if dx == 0 and dy == 0:
        return bgr, mask_bool
    h, w = mask_bool.shape
    mat = np.array([[1.0, 0.0, float(dx)], [0.0, 1.0, float(dy)]], dtype=np.float64)
    shifted_bgr = cv2.warpAffine(
        bgr, mat, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=(0, 0, 0)
    )
    shifted_m = (
        cv2.warpAffine(
            mask_bool.astype(np.uint8) * 255,
            mat,
            (w, h),
            flags=cv2.INTER_NEAREST,
            borderMode=cv2.BORDER_CONSTANT,
            borderValue=0,
        )
        > 127
    )
    return shifted_bgr, shifted_m


def _refine_layer_seam_offset(
    layer_bgr: np.ndarray,
    layer_mask: np.ndarray,
    placed_bgr: np.ndarray,
    placed_mask: np.ndarray,
    max_shift_px: int,
) -> tuple[np.ndarray, np.ndarray]:
    """Bounded local pixel nudge (<= max_shift_px) maximizing seam contact & color agreement."""
    if max_shift_px <= 0 or not np.any(layer_mask) or not np.any(placed_mask):
        return layer_bgr, layer_mask

    ys, xs = np.where(layer_mask)
    pad = max_shift_px + 8
    h, w = layer_mask.shape
    y0, y1 = max(0, int(ys.min()) - pad), min(h, int(ys.max()) + pad + 1)
    x0, x1 = max(0, int(xs.min()) - pad), min(w, int(xs.max()) + pad + 1)

    roi_placed_m = placed_mask[y0:y1, x0:x1]
    if not np.any(roi_placed_m):
        return layer_bgr, layer_mask

    roi_placed_bgr = placed_bgr[y0:y1, x0:x1].astype(np.float32)
    roi_layer_bgr = layer_bgr[y0:y1, x0:x1]
    roi_layer_m = layer_mask[y0:y1, x0:x1]

    k3 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
    placed_ring = cv2.dilate(roi_placed_m.astype(np.uint8), k3, iterations=2) > 0
    placed_seam_band = placed_ring & (~roi_placed_m)
    if not np.any(placed_seam_band):
        return layer_bgr, layer_mask

    layer_area = max(1, int(np.count_nonzero(roi_layer_m)))

    def score_shift(dx: int, dy: int) -> float:
        sb, sm = _shift_layer(roi_layer_bgr, roi_layer_m, dx, dy)
        overlap = sm & roi_placed_m
        ov_count = int(np.count_nonzero(overlap))
        if ov_count > int(0.018 * layer_area):
            return -1e6

        touch_fill = int(np.count_nonzero(sm & placed_seam_band))
        if touch_fill == 0 and ov_count == 0:
            return -1e5

        # Compare edge pixel brightness/color consistency across touching boundary
        cand_ring = (cv2.dilate(sm.astype(np.uint8), k3, iterations=1) > 0) & roi_placed_m
        placed_edge = (cv2.dilate(roi_placed_m.astype(np.uint8), k3, iterations=1) > 0) & sm
        if np.any(cand_ring) and np.any(placed_edge):
            mean_diff = float(np.mean(np.abs(sb[placed_edge].astype(np.float32) - roi_placed_bgr[cand_ring].mean(axis=0))))
        else:
            mean_diff = 18.0

        return float(touch_fill) * 2.5 - float(ov_count) * 5.5 - mean_diff * 0.45

    best_score = score_shift(0, 0)
    best_dx, best_dy = 0, 0
    step = 1 if max_shift_px <= 3 else 2
    for dy in range(-max_shift_px, max_shift_px + 1, step):
        for dx in range(-max_shift_px, max_shift_px + 1, step):
            if dx == 0 and dy == 0:
                continue
            sc = score_shift(dx, dy)
            if sc > best_score + 1.5:
                best_score = sc
                best_dx, best_dy = dx, dy

    # Fine 1px polish around coarse optimum when step > 1
    if step > 1:
        for dy in range(best_dy - 1, best_dy + 2):
            for dx in range(best_dx - 1, best_dx + 2):
                if abs(dx) <= max_shift_px and abs(dy) <= max_shift_px:
                    sc = score_shift(dx, dy)
                    if sc > best_score + 0.5:
                        best_score = sc
                        best_dx, best_dy = dx, dy

    if best_dx == 0 and best_dy == 0:
        return layer_bgr, layer_mask
    return _shift_layer(layer_bgr, layer_mask, best_dx, best_dy)


def _sample_paper_lab(bgr: np.ndarray, mask: np.ndarray) -> np.ndarray | None:
    """Estimate bright paper backdrop LAB tone inside mask (excluding dark ink/text)."""
    if int(np.count_nonzero(mask)) < 40:
        return None
    lab = cv2.cvtColor(bgr, cv2.COLOR_BGR2LAB).astype(np.float32)
    l_vals = lab[mask, 0]
    thresh = float(np.percentile(l_vals, 55.0))
    paper = mask & (lab[:, :, 0] >= thresh)
    if int(np.count_nonzero(paper)) < 20:
        paper = mask
    return np.median(lab[paper], axis=0)


def _equalize_fragment_exposure(bgr: np.ndarray, mask: np.ndarray, target_lab: np.ndarray) -> np.ndarray:
    """Harmonize paper luminance and white balance toward reference fragment cleanly."""
    frag_lab = _sample_paper_lab(bgr, mask)
    if frag_lab is None:
        return bgr
    lab = cv2.cvtColor(bgr, cv2.COLOR_BGR2LAB).astype(np.float32)
    l_gain = float(np.clip(target_lab[0] / max(frag_lab[0], 12.0), 0.84, 1.20))
    da = float(np.clip(target_lab[1] - frag_lab[1], -10.0, 10.0))
    db = float(np.clip(target_lab[2] - frag_lab[2], -10.0, 10.0))

    # Apply correction weighted cleanly across foreground mask
    corrected = lab.copy()
    corrected[mask, 0] = np.clip(lab[mask, 0] * l_gain, 0.0, 255.0)
    corrected[mask, 1] = np.clip(lab[mask, 1] + da * 0.75, 0.0, 255.0)
    corrected[mask, 2] = np.clip(lab[mask, 2] + db * 0.75, 0.0, 255.0)
    return cv2.cvtColor(corrected.astype(np.uint8), cv2.COLOR_LAB2BGR)


def _stroke_map(bgr: np.ndarray, mask: np.ndarray) -> np.ndarray:
    """Detect dark interior ink/ruled lines strictly inside mask (dist >= 3px) without rim noise."""
    if not np.any(mask):
        return np.zeros(mask.shape, dtype=bool)
    dist = cv2.distanceTransform(mask.astype(np.uint8), cv2.DIST_L2, 5)
    interior = mask & (dist >= 3.0)
    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY).astype(np.float32)
    med = cv2.medianBlur(gray.astype(np.uint8), 21).astype(np.float32)
    return interior & ((med - gray) > 14.0)


def _local_paper_lightness(lab_l: np.ndarray, fg_mask: np.ndarray) -> np.ndarray:
    """Estimate smooth local paper luminance inside fg_mask for adaptive shadow-rim detection."""
    mask_f = fg_mask.astype(np.float32)
    weighted = np.where(fg_mask, lab_l, 0.0)
    num = cv2.GaussianBlur(weighted, (31, 31), 0)
    den = np.maximum(cv2.GaussianBlur(mask_f, (31, 31), 0), 1e-3)
    return num / den


def _torn_rim_weight_mask(mask: np.ndarray) -> np.ndarray:
    """Identify boundary pixels inside true convex-hull concavities (>= 7px deep torn seams)."""
    contours, _ = cv2.findContours(mask.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        return np.zeros(mask.shape, dtype=bool)
    largest = max(contours, key=cv2.contourArea)
    hull_mask = np.zeros(mask.shape, dtype=np.uint8)
    cv2.drawContours(hull_mask, [cv2.convexHull(largest)], -1, 255, thickness=-1)
    concavities = ((hull_mask > 127) & (~mask)).astype(np.uint8) * 255
    deep_concavities = cv2.morphologyEx(concavities, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7))) > 127
    if not np.any(deep_concavities):
        return np.zeros(mask.shape, dtype=bool)
    near_concavity = cv2.dilate(deep_concavities.astype(np.uint8), cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (11, 11)), iterations=1) > 0
    eroded = cv2.erode(mask.astype(np.uint8), cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)), iterations=2) > 0
    return (mask & (~eroded)) & near_concavity


def _refine_layer_seam_with_tilt(
    layer_bgr: np.ndarray,
    layer_mask: np.ndarray,
    placed_bgr: np.ndarray,
    placed_mask: np.ndarray,
    max_shift_px: int,
) -> tuple[np.ndarray, np.ndarray]:
    """Refine layer pose using bounded micro-tilt (-1.5..+1.5 deg) and pixel shift on local ROI."""
    if max_shift_px < 6 or not np.any(layer_mask) or not np.any(placed_mask):
        return _refine_layer_seam_offset(layer_bgr, layer_mask, placed_bgr, placed_mask, max_shift_px)

    h, w = layer_mask.shape
    ys, xs = np.where(layer_mask)
    pad = max_shift_px + 20
    rx0, rx1 = max(0, int(xs.min()) - pad), min(w, int(xs.max()) + pad + 1)
    ry0, ry1 = max(0, int(ys.min()) - pad), min(h, int(ys.max()) + pad + 1)

    roi_pb = placed_bgr[ry0:ry1, rx0:rx1]
    roi_pm = placed_mask[ry0:ry1, rx0:rx1]
    if not np.any(roi_pm):
        return layer_bgr, layer_mask

    roi_lb = layer_bgr[ry0:ry1, rx0:rx1]
    roi_lm = layer_mask[ry0:ry1, rx0:rx1]
    rh, rw = roi_lm.shape
    rys, rxs = np.where(roi_lm)
    cx, cy = float(rxs.mean()), float(rys.mean())
    layer_area = max(1, int(np.count_nonzero(roi_lm)))

    k5 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))
    u_ring = (cv2.dilate(roi_pm.astype(np.uint8), k5, iterations=1) > 0) & (~roi_pm)
    u_stroke_near = cv2.dilate(_stroke_map(roi_pb, roi_pm).astype(np.uint8), k5, iterations=1) > 0

    best_roi_pair = _refine_layer_seam_offset(roi_lb, roi_lm, roi_pb, roi_pm, max_shift_px)
    best_score = -1e12
    for dtheta in (-3.0, -2.0, -1.0, -0.5, 0.0, 0.5, 1.0, 2.0, 3.0):
        if abs(dtheta) < 1e-6:
            rb, rm = roi_lb, roi_lm
        else:
            mat = cv2.getRotationMatrix2D((cx, cy), -dtheta, 1.0)
            rb = cv2.warpAffine(roi_lb, mat, (rw, rh), flags=cv2.INTER_LINEAR, borderValue=(0, 0, 0))
            rm = (
                cv2.warpAffine(roi_lm.astype(np.uint8) * 255, mat, (rw, rh), flags=cv2.INTER_NEAREST, borderValue=0)
                > 127
            )
        tb, tm = _refine_layer_seam_offset(rb, rm, roi_pb, roi_pm, max_shift_px)
        ov = int(np.count_nonzero(tm & roi_pm))
        if ov > int(0.018 * layer_area):
            continue
        touch = int(np.count_nonzero(tm & u_ring))
        stroke_hits = int(np.count_nonzero(_stroke_map(tb, tm) & u_stroke_near))
        sc = float(touch) * 2.5 - float(ov) * 5.5 + float(stroke_hits) * 10.0
        if sc > best_score:
            best_score = sc
            best_roi_pair = (tb, tm)

    out_bgr = np.zeros_like(layer_bgr)
    out_mask = np.zeros_like(layer_mask)
    out_bgr[ry0:ry1, rx0:rx1] = best_roi_pair[0]
    out_mask[ry0:ry1, rx0:rx1] = best_roi_pair[1]
    return out_bgr, out_mask


def build_seamless_rgba_composite(
    layers_high_to_low: list[SeamLayer],
    canvas_w: int,
    canvas_h: int,
    *,
    seam_refine_px: int = 3,
    equalize_exposure: bool = True,
    feather_radius_px: float = 2.5,
    bridge_micro_gaps_px: int = 5,
) -> np.ndarray:
    """Produce a seamlessly blended, tone-harmonized RGBA page image from ordered fragment layers."""
    if not layers_high_to_low:
        return np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)

    # Crop internal morphological & blending work strictly to active union ROI to keep large A4 canvases fast
    xs_all: list[int] = []
    ys_all: list[int] = []
    for layer in layers_high_to_low:
        ys, xs = np.where(layer.fg_mask)
        if xs.size > 0:
            xs_all.extend([int(xs.min()), int(xs.max())])
            ys_all.extend([int(ys.min()), int(ys.max())])
    if not xs_all:
        return np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)

    roi_pad = max(24, seam_refine_px + 12, bridge_micro_gaps_px + 10)
    rx0 = max(0, min(xs_all) - roi_pad)
    ry0 = max(0, min(ys_all) - roi_pad)
    rx1 = min(canvas_w, max(xs_all) + roi_pad + 1)
    ry1 = min(canvas_h, max(ys_all) + roi_pad + 1)

    if (rx1 - rx0) * (ry1 - ry0) < int(0.85 * canvas_w * canvas_h):
        cropped_layers = [
            SeamLayer(
                fragment_id=l.fragment_id,
                warped_bgr=l.warped_bgr[ry0:ry1, rx0:rx1],
                fg_mask=l.fg_mask[ry0:ry1, rx0:rx1],
                is_locked=l.is_locked,
            )
            for l in layers_high_to_low
        ]
        roi_rgba = _build_seamless_rgba_composite_roi(
            cropped_layers,
            rx1 - rx0,
            ry1 - ry0,
            seam_refine_px=seam_refine_px,
            equalize_exposure=equalize_exposure,
            feather_radius_px=feather_radius_px,
            bridge_micro_gaps_px=bridge_micro_gaps_px,
        )
        full_rgba = np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)
        full_rgba[ry0:ry1, rx0:rx1] = roi_rgba
        return full_rgba

    return _build_seamless_rgba_composite_roi(
        layers_high_to_low,
        canvas_w,
        canvas_h,
        seam_refine_px=seam_refine_px,
        equalize_exposure=equalize_exposure,
        feather_radius_px=feather_radius_px,
        bridge_micro_gaps_px=bridge_micro_gaps_px,
    )


def _build_seamless_rgba_composite_roi(
    layers_high_to_low: list[SeamLayer],
    canvas_w: int,
    canvas_h: int,
    *,
    seam_refine_px: int = 3,
    equalize_exposure: bool = True,
    feather_radius_px: float = 2.5,
    bridge_micro_gaps_px: int = 5,
) -> np.ndarray:
    """Core seamless blending pipeline operating cleanly on a compact ROI buffer."""
    if not layers_high_to_low:
        return np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)

    # 1. Refine seam alignments greedily starting from highest-authority anchor layer
    anchor = layers_high_to_low[0]
    anchor_bgr = anchor.warped_bgr
    anchor_mask = anchor.fg_mask.copy()
    target_lab = _sample_paper_lab(anchor_bgr, anchor_mask)

    refined: list[tuple[np.ndarray, np.ndarray]] = [(anchor_bgr, anchor_mask)]
    union_mask = anchor_mask.copy()
    running_bgr = anchor_bgr.copy()

    for layer in layers_high_to_low[1:]:
        sb, sm = layer.warped_bgr, layer.fg_mask
        if not layer.is_locked and seam_refine_px > 0:
            sb, sm = _refine_layer_seam_with_tilt(sb, sm, running_bgr, union_mask, seam_refine_px)
        if equalize_exposure and target_lab is not None:
            sb = _equalize_fragment_exposure(sb, sm, target_lab)
        refined.append((sb, sm))
        new_px = sm & (~union_mask)
        running_bgr[new_px] = sb[new_px]
        union_mask |= sm

    # 2. Compute smooth boundary weights while down-weighting dark torn-paper bevel & curl shadows
    raw_masks = [m for _, m in refined]
    k_contact = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9))
    accum_bgr = np.zeros((canvas_h, canvas_w, 3), dtype=np.float32)
    accum_w = np.zeros((canvas_h, canvas_w), dtype=np.float32)
    shadow_rim_union = np.zeros((canvas_h, canvas_w), dtype=bool)
    dark_curl_union = np.zeros((canvas_h, canvas_w), dtype=bool)
    clean_any = np.zeros((canvas_h, canvas_w), dtype=bool)

    for idx, (bgr, fg) in enumerate(refined):
        if not np.any(fg):
            continue
        other_dilated = np.zeros((canvas_h, canvas_w), dtype=bool)
        for j, om in enumerate(raw_masks):
            if j != idx:
                other_dilated |= cv2.dilate(om.astype(np.uint8), k_contact, iterations=1) > 0

        dist = cv2.distanceTransform(fg.astype(np.uint8), cv2.DIST_L2, 5)
        in_seam = other_dilated & fg
        if feather_radius_px > 0.25:
            ramp = np.clip(dist / float(feather_radius_px), 0.05, 1.0)
            weight = np.where(fg, np.where(in_seam, ramp, 1.0), 0.0).astype(np.float32)
        else:
            weight = fg.astype(np.float32)

        # Suppress shadowed / brownish torn-edge bevel along internal seams while keeping cool blue ink
        lab_l = cv2.cvtColor(bgr, cv2.COLOR_BGR2LAB)[:, :, 0].astype(np.float32)
        local_l = _local_paper_lightness(lab_l, fg)
        b_ch = bgr[:, :, 0].astype(np.int16)
        r_ch = bgr[:, :, 2].astype(np.int16)
        not_blue_ink = (b_ch - r_ch) < 14
        is_rim_bevel = in_seam & (dist <= 5.0) & (lab_l < local_l - 8.0) & not_blue_ink
        is_dark_curl = fg & (dist <= 3.5) & (lab_l < local_l - 38.0) & not_blue_ink

        shadow_rim_union |= is_rim_bevel
        dark_curl_union |= is_dark_curl
        clean_any |= fg & (~(is_rim_bevel | is_dark_curl))
        weight = np.where(is_rim_bevel | is_dark_curl, 0.01, weight)

        authority = max(0.35, 1.0 - idx * 0.08)
        weight *= authority
        accum_bgr += bgr.astype(np.float32) * weight[:, :, None]
        accum_w += weight

    vis = accum_w > 1e-6
    blended_bgr = np.zeros((canvas_h, canvas_w, 3), dtype=np.uint8)
    blended_bgr[vis] = np.clip(accum_bgr[vis] / accum_w[vis, None], 0.0, 255.0).astype(np.uint8)

    # Trim exposed near-black outer curl shadows (only when adjacent pixels were cleanly stripped)
    exposed_curl = dark_curl_union & (~clean_any)
    if np.any(exposed_curl):
        near_two = np.zeros((canvas_h, canvas_w), dtype=np.int16)
        k_curl = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (17, 17))
        for fg in raw_masks:
            near_two += (cv2.dilate(fg.astype(np.uint8), k_curl, iterations=1) > 0).astype(np.int16)
        # Drop pure shadow specks inside concave inter-fragment notches; inpaint interior seam scars below
        outer_curl_drop = exposed_curl & (near_two < 2)
        vis &= ~outer_curl_drop

    # 3. Heal hairline seam cracks AND exposed internal bevel scars via Telea inpainting
    if len(refined) >= 2:
        k_size = max(5, int(bridge_micro_gaps_px) * 2 + 1) if bridge_micro_gaps_px >= 2 else 9
        k_bridge = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (k_size, k_size))
        closed_union = cv2.morphologyEx(vis.astype(np.uint8) * 255, cv2.MORPH_CLOSE, k_bridge) > 127
        candidate_gaps = closed_union & (~vis)
        touch_counts = np.zeros((canvas_h, canvas_w), dtype=np.int16)
        for fg in raw_masks:
            touch_counts += (cv2.dilate(fg.astype(np.uint8), k_bridge, iterations=1) > 0).astype(np.int16)
        seam_crack = candidate_gaps & (touch_counts >= 2) if bridge_micro_gaps_px >= 2 else np.zeros((canvas_h, canvas_w), dtype=bool)
        exposed_bevel = (shadow_rim_union | dark_curl_union) & (~clean_any) & vis
        heal_mask = seam_crack | exposed_bevel
        if np.any(heal_mask):
            k3 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
            b_minus_r = blended_bgr[:, :, 0].astype(np.int16) - blended_bgr[:, :, 2].astype(np.int16)
            blend_l = cv2.cvtColor(blended_bgr, cv2.COLOR_BGR2LAB)[:, :, 0]
            heal_ring = (cv2.dilate(seam_crack.astype(np.uint8), k3, iterations=1) > 0) & vis & (b_minus_r < 14) & (blend_l < 192)
            heal_mask = heal_mask | heal_ring
            inpaint_src = blended_bgr.copy()
            if np.any(vis):
                inpaint_src[~vis] = np.percentile(blended_bgr[vis], 70.0, axis=0).astype(np.uint8)
            inpainted = cv2.inpaint(inpaint_src, heal_mask.astype(np.uint8) * 255, 5, cv2.INPAINT_TELEA)
            blended_bgr[heal_mask] = inpainted[heal_mask]
            vis |= seam_crack

    out_rgb = cv2.cvtColor(blended_bgr, cv2.COLOR_BGR2RGB)
    out_rgb[~vis] = 0
    alpha = np.where(vis, np.uint8(255), np.uint8(0))
    return np.dstack([out_rgb, alpha])


def crop_rgba_to_content(rgba: np.ndarray, padding_px: int = 24) -> np.ndarray:
    """Tight-crop an RGBA composite around non-transparent pixels with clean uniform margin."""
    alpha = rgba[:, :, 3] > 0
    ys, xs = np.where(alpha)
    if xs.size == 0:
        return rgba
    h, w = rgba.shape[:2]
    x0 = max(0, int(xs.min()) - padding_px)
    y0 = max(0, int(ys.min()) - padding_px)
    x1 = min(w, int(xs.max()) + padding_px + 1)
    y1 = min(h, int(ys.max()) + padding_px + 1)
    return rgba[y0:y1, x0:x1].copy()


def rotate_rgba_cardinal_upright(rgba: np.ndarray) -> np.ndarray:
    """Choose the cardinal orientation (0, 90, 180, 270) giving cleanest horizontal text/OCR score."""
    h, w = rgba.shape[:2]
    if min(h, w) < 40 or not np.any(rgba[:, :, 3] > 0):
        return rgba

    try:
        from app.ocr.paddle_engine import get_ocr_engine

        engine = get_ocr_engine()
        if not engine.is_available:
            return rgba
    except Exception:
        return rgba

    # Downscale large composites temporarily for fast orientation scoring
    rgb = rgba[:, :, :3].copy()
    bg_mask = rgba[:, :, 3] == 0
    rgb[bg_mask] = 255
    bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
    max_dim = max(bgr.shape[:2])
    if max_dim > 960:
        scale = 960.0 / float(max_dim)
        bgr = cv2.resize(bgr, (max(32, int(bgr.shape[1] * scale)), max(32, int(bgr.shape[0] * scale))), interpolation=cv2.INTER_AREA)

    best_k = 0
    best_score = -1.0
    candidates = [
        (0, None),
        (90, cv2.ROTATE_90_CLOCKWISE),
        (180, cv2.ROTATE_180),
        (270, cv2.ROTATE_90_COUNTERCLOCKWISE),
    ]
    for rot_deg, cv_flag in candidates:
        test_img = bgr if cv_flag is None else cv2.rotate(bgr, cv_flag)
        try:
            raw = engine.recognize(test_img)
        except Exception:
            continue
        horiz_score = 0.0
        for box, txt, conf in raw:
            alnum = sum(ch.isalnum() for ch in txt)
            if alnum == 0:
                continue
            xs = [pt[0] for pt in box]
            ys = [pt[1] for pt in box]
            bw = max(xs) - min(xs)
            bh = max(ys) - min(ys)
            # Strongly reward boxes that are wider than tall (horizontal reading lines)
            orient_factor = 1.25 if bw >= bh * 1.15 else 0.20
            horiz_score += float(conf) * (alnum ** 0.5) * orient_factor
        if horiz_score > best_score:
            best_score = horiz_score
            best_k = rot_deg

    if best_k == 90:
        return cv2.rotate(rgba, cv2.ROTATE_90_CLOCKWISE)
    if best_k == 180:
        return cv2.rotate(rgba, cv2.ROTATE_180)
    if best_k == 270:
        return cv2.rotate(rgba, cv2.ROTATE_90_COUNTERCLOCKWISE)
    return rgba


def _rotate_rgba_free(rgba: np.ndarray, angle_deg_cw: float) -> np.ndarray:
    """Rotate tight RGBA cutout clockwise by arbitrary degrees while expanding canvas cleanly."""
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
    return crop_rgba_to_content(np.dstack([rgb, alpha]), padding_px=2)


def _score_composite_pose(
    *,
    ang_list: list[float],
    part_rgba: np.ndarray,
    m1_canvas: np.ndarray,
    ring1: np.ndarray,
    torn_ring1: np.ndarray,
    s1_near: np.ndarray,
    w1: int,
    h1: int,
    pad: int,
    m1_area: int,
    step: int,
    work_scale: float,
    center_rel: tuple[int, int] | None = None,
    radius: int | None = None,
) -> tuple[float, float, int, int, np.ndarray] | None:
    """Search discrete rotations & translations scoring torn-seam fit, stroke continuity, and outer flushness."""
    ch, cw = m1_canvas.shape
    min_touch = max(10, int(round(42 * work_scale)))
    min_torn = max(4, int(round(18 * work_scale)))
    best: tuple[float, float, int, int, np.ndarray] | None = None
    k_seam_in = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (max(5, int(round(11 * work_scale)) | 1), max(5, int(round(11 * work_scale)) | 1)))

    for ang in ang_list:
        p_rot_full = _rotate_rgba_free(part_rgba, ang)
        if work_scale < 0.99:
            p_rot = cv2.resize(
                p_rot_full,
                (max(8, int(round(p_rot_full.shape[1] * work_scale))), max(8, int(round(p_rot_full.shape[0] * work_scale)))),
                interpolation=cv2.INTER_AREA,
            )
            p_rot[:, :, 3] = np.where(p_rot[:, :, 3] > 127, 255, 0)
        else:
            p_rot = p_rot_full

        h2, w2 = p_rot.shape[:2]
        m2_loc = p_rot[:, :, 3] > 0
        t2_loc = _torn_rim_weight_mask(m2_loc)
        s2_loc = _stroke_map(cv2.cvtColor(p_rot[:, :, :3], cv2.COLOR_RGB2BGR), m2_loc)
        m2_area = max(1, int(np.count_nonzero(m2_loc)))
        max_ov = int(0.035 * min(m1_area, m2_area))
        rim2 = m2_loc & (~(cv2.erode(m2_loc.astype(np.uint8), cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)), iterations=1) > 0))
        s2_seam = s2_loc & (cv2.dilate(rim2.astype(np.uint8), k_seam_in, iterations=1) > 0)

        if center_rel is not None and radius is not None:
            cx0, cy0 = pad + center_rel[0], pad + center_rel[1]
            y_range = range(cy0 - radius, cy0 + radius + 1, step)
            x_range = range(cx0 - radius, cx0 + radius + 1, step)
        else:
            y_range = range(pad - h2 - 8, pad + h1 + 8, step)
            x_range = range(pad - w2 - 8, pad + w1 + 8, step)

        for dy in y_range:
            if dy + h2 <= pad - 4 or dy >= pad + h1 + 4:
                continue
            y0, y1 = max(0, dy), min(ch, dy + h2)
            sy0, sy1 = y0 - dy, y0 - dy + (y1 - y0)
            if y1 <= y0:
                continue
            for dx in x_range:
                if dx + w2 <= pad - 4 or dx >= pad + w1 + 4:
                    continue
                x0, x1 = max(0, dx), min(cw, dx + w2)
                sx0, sx1 = x0 - dx, x0 - dx + (x1 - x0)
                if x1 <= x0:
                    continue
                sub_m2 = m2_loc[sy0:sy1, sx0:sx1]
                ov = int(np.count_nonzero(m1_canvas[y0:y1, x0:x1] & sub_m2))
                if ov > max_ov:
                    continue
                touch = int(np.count_nonzero(ring1[y0:y1, x0:x1] & sub_m2))
                if touch < min_touch:
                    continue
                torn_touch = int(np.count_nonzero(torn_ring1[y0:y1, x0:x1] & t2_loc[sy0:sy1, sx0:sx1]))
                if torn_touch < min_torn:
                    torn_touch += int(np.count_nonzero(torn_ring1[y0:y1, x0:x1] & sub_m2)) // 2

                bx0, by0 = min(pad, dx), min(pad, dy)
                bx1, by1 = max(pad + w1, dx + w2), max(pad + h1, dy + h2)
                bw, bh = max(1, bx1 - bx0), max(1, by1 - by0)
                union_area = m1_area + m2_area - ov
                fill_ratio = float(union_area) / float(bw * bh)
                compactness = math.sqrt(float(max(1, union_area))) / float(bw + bh)

                stroke_hits = int(np.count_nonzero(s1_near[y0:y1, x0:x1] & s2_seam[sy0:sy1, sx0:sx1]))

                ov_x = max(0, min(pad + w1, dx + w2) - max(pad, dx))
                ov_y = max(0, min(pad + h1, dy + h2) - max(pad, dy))
                if ov_x >= 0.55 * min(w1, w2):
                    # Snap to closest outer vertical margin (left or right) instead of centering smaller scraps
                    margin_align = -min(abs(dx - pad), abs((dx + w2) - (pad + w1)))
                elif ov_y >= 0.55 * min(h1, h2):
                    margin_align = -min(abs(dy - pad), abs((dy + h2) - (pad + h1)))
                else:
                    margin_align = -min(abs(dx - pad), abs((dx + w2) - (pad + w1))) - min(abs(dy - pad), abs((dy + h2) - (pad + h1)))

                inv_s = 1.0 / max(work_scale, 0.2)
                sc = (
                    float(torn_touch) * inv_s * 2.4
                    + float(touch) * inv_s * 0.8
                    - float(ov) * inv_s * 1.8
                    + fill_ratio * 1400.0
                    + compactness * 1600.0
                    + float(stroke_hits) * inv_s * 20.0
                    + float(margin_align) * inv_s * 0.85
                )
                if best is None or sc > best[0]:
                    best = (sc, ang, dx - pad, dy - pad, p_rot_full)
    return best


def _find_best_composite_attachment(
    base_rgba: np.ndarray,
    part_rgba: np.ndarray,
    orient_prealigned: bool,
    base_orient_deg: float | None = None,
    part_orient_deg: float | None = None,
) -> tuple[np.ndarray, int, int, float] | None:
    """Find coarse + sub-degree fine rotation and translation attaching part_rgba onto base_rgba."""
    h1, w1 = base_rgba.shape[:2]
    m1_raw = base_rgba[:, :, 3] > 0
    if not np.any(m1_raw) or not np.any(part_rgba[:, :, 3] > 0):
        return None

    work_scale = min(1.0, 220.0 / float(max(h1, w1, part_rgba.shape[0], part_rgba.shape[1])))
    if work_scale < 0.99:
        b_small = cv2.resize(
            base_rgba,
            (max(16, int(round(w1 * work_scale))), max(16, int(round(h1 * work_scale)))),
            interpolation=cv2.INTER_AREA,
        )
        b_small[:, :, 3] = np.where(b_small[:, :, 3] > 127, 255, 0)
    else:
        work_scale = 1.0
        b_small = base_rgba

    hs, ws = b_small.shape[:2]
    m1_s = b_small[:, :, 3] > 0
    ms_area = max(1, int(np.count_nonzero(m1_s)))
    k_c = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5 if work_scale < 0.6 else 7, 5 if work_scale < 0.6 else 7))
    k_sc = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9 if work_scale < 0.6 else 13, 9 if work_scale < 0.6 else 13))
    pad_s = max(ws, hs, int(round(max(part_rgba.shape[:2]) * work_scale))) + 24
    cw_s, ch_s = ws + 2 * pad_s, hs + 2 * pad_s

    m1_c_s = np.zeros((ch_s, cw_s), dtype=bool)
    m1_c_s[pad_s : pad_s + hs, pad_s : pad_s + ws] = m1_s
    t1_c_s = np.zeros((ch_s, cw_s), dtype=bool)
    t1_c_s[pad_s : pad_s + hs, pad_s : pad_s + ws] = _torn_rim_weight_mask(m1_s)
    s1_c_s = np.zeros((ch_s, cw_s), dtype=bool)
    s1_c_s[pad_s : pad_s + hs, pad_s : pad_s + ws] = _stroke_map(cv2.cvtColor(b_small[:, :, :3], cv2.COLOR_RGB2BGR), m1_s)

    ring1_s = (cv2.dilate(m1_c_s.astype(np.uint8), k_c, iterations=1) > 0) & (~m1_c_s)
    torn_ring1_s = (cv2.dilate(t1_c_s.astype(np.uint8), k_c, iterations=1) > 0) & (~m1_c_s)
    s1_near_s = cv2.dilate(s1_c_s.astype(np.uint8), k_sc, iterations=1) > 0

    if orient_prealigned:
        angle_candidates = [-6.0, -4.0, -2.0, 0.0, 2.0, 4.0, 6.0]
    elif base_orient_deg is not None and part_orient_deg is not None:
        base_rot = float(base_orient_deg) - float(part_orient_deg)
        angle_candidates = [base_rot + d for d in (-6.0, -4.0, -2.0, 0.0, 2.0, 4.0, 6.0)]
    else:
        angle_candidates = [c + d for c in (0.0, 90.0, 180.0, 270.0) for d in (-4.0, 0.0, 4.0)]

    coarse = _score_composite_pose(
        ang_list=angle_candidates,
        part_rgba=part_rgba,
        m1_canvas=m1_c_s,
        ring1=ring1_s,
        torn_ring1=torn_ring1_s,
        s1_near=s1_near_s,
        w1=ws,
        h1=hs,
        pad=pad_s,
        m1_area=ms_area,
        step=2,
        work_scale=work_scale,
    )
    if coarse is None:
        return None

    best_sc0, ang0, rel_dx_s, rel_dy_s, _ = coarse
    est_dx = int(round(rel_dx_s / work_scale))
    est_dy = int(round(rel_dy_s / work_scale))

    k7 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7))
    k13 = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (13, 13))
    m1_area = max(1, int(np.count_nonzero(m1_raw)))
    pad_f = max(w1, h1, part_rgba.shape[1], part_rgba.shape[0]) + 32
    cw_f, ch_f = w1 + 2 * pad_f, h1 + 2 * pad_f
    m1_f = np.zeros((ch_f, cw_f), dtype=bool)
    m1_f[pad_f : pad_f + h1, pad_f : pad_f + w1] = m1_raw
    t1_f = np.zeros((ch_f, cw_f), dtype=bool)
    t1_f[pad_f : pad_f + h1, pad_f : pad_f + w1] = _torn_rim_weight_mask(m1_raw)
    s1_f = np.zeros((ch_f, cw_f), dtype=bool)
    s1_f[pad_f : pad_f + h1, pad_f : pad_f + w1] = _stroke_map(cv2.cvtColor(base_rgba[:, :, :3], cv2.COLOR_RGB2BGR), m1_raw)

    ring1_f = (cv2.dilate(m1_f.astype(np.uint8), k7, iterations=1) > 0) & (~m1_f)
    torn_ring1_f = (cv2.dilate(t1_f.astype(np.uint8), k7, iterations=1) > 0) & (~m1_f)
    s1_near_f = cv2.dilate(s1_f.astype(np.uint8), k13, iterations=1) > 0

    fine_ang = _score_composite_pose(
        ang_list=[ang0 + da for da in (-1.5, -1.0, -0.5, 0.0, 0.5, 1.0, 1.5)],
        part_rgba=part_rgba,
        m1_canvas=m1_f,
        ring1=ring1_f,
        torn_ring1=torn_ring1_f,
        s1_near=s1_near_f,
        w1=w1,
        h1=h1,
        pad=pad_f,
        m1_area=m1_area,
        step=2,
        work_scale=1.0,
        center_rel=(est_dx, est_dy),
        radius=max(10, int(round(5.0 / work_scale))),
    )
    if fine_ang is None:
        return _rotate_rgba_free(part_rgba, ang0), est_dx, est_dy, best_sc0

    _, best_ang_f, dx_a, dy_a, p_best_ang = fine_ang
    polish = _score_composite_pose(
        ang_list=[best_ang_f],
        part_rgba=part_rgba,
        m1_canvas=m1_f,
        ring1=ring1_f,
        torn_ring1=torn_ring1_f,
        s1_near=s1_near_f,
        w1=w1,
        h1=h1,
        pad=pad_f,
        m1_area=m1_area,
        step=1,
        work_scale=1.0,
        center_rel=(dx_a, dy_a),
        radius=3,
    )
    if polish is None:
        return p_best_ang, dx_a, dy_a, fine_ang[0]
    best_sc_f, _, best_dx, best_dy, p_best_full = polish
    return p_best_full, best_dx, best_dy, best_sc_f


def _merge_two_composites(
    base_rgba: np.ndarray,
    part_rot: np.ndarray,
    rel_dx: int,
    rel_dy: int,
    *,
    equalize_exposure: bool,
    feather_radius_px: float,
    bridge_micro_gaps_px: int,
) -> np.ndarray:
    """Composite two aligned RGBA sub-assemblies into a seamless tight-cropped RGBA image."""
    h1, w1 = base_rgba.shape[:2]
    h2, w2 = part_rot.shape[:2]
    min_x, min_y = min(0, rel_dx), min(0, rel_dy)
    max_x, max_y = max(w1, rel_dx + w2), max(h1, rel_dy + h2)
    out_w, out_h = max(1, max_x - min_x), max(1, max_y - min_y)
    bx0, by0 = -min_x, -min_y
    px0, py0 = rel_dx - min_x, rel_dy - min_y

    b_bgr_canvas = np.zeros((out_h, out_w, 3), dtype=np.uint8)
    b_mask = np.zeros((out_h, out_w), dtype=bool)
    b_bgr_canvas[by0 : by0 + h1, bx0 : bx0 + w1] = cv2.cvtColor(base_rgba[:, :, :3], cv2.COLOR_RGB2BGR)
    b_mask[by0 : by0 + h1, bx0 : bx0 + w1] = base_rgba[:, :, 3] > 0

    p_bgr_canvas = np.zeros((out_h, out_w, 3), dtype=np.uint8)
    p_mask = np.zeros((out_h, out_w), dtype=bool)
    p_bgr_canvas[py0 : py0 + h2, px0 : px0 + w2] = cv2.cvtColor(part_rot[:, :, :3], cv2.COLOR_RGB2BGR)
    p_mask[py0 : py0 + h2, px0 : px0 + w2] = part_rot[:, :, 3] > 0

    merged = build_seamless_rgba_composite(
        [
            SeamLayer(fragment_id="base", warped_bgr=b_bgr_canvas, fg_mask=b_mask, is_locked=True),
            SeamLayer(fragment_id="part", warped_bgr=p_bgr_canvas, fg_mask=p_mask, is_locked=False),
        ],
        out_w,
        out_h,
        seam_refine_px=0,
        equalize_exposure=equalize_exposure,
        feather_radius_px=feather_radius_px,
        bridge_micro_gaps_px=bridge_micro_gaps_px,
    )
    return crop_rgba_to_content(merged, padding_px=2)


def _encode_step_snapshot_png(rgba: np.ndarray, max_dim: int = 720, bg_rgb: tuple[int, int, int] = (15, 23, 42)) -> bytes:
    """Render compact slate-backed PNG snapshot for interactive assembly replay."""
    h, w = rgba.shape[:2]
    rgb = rgba[:, :, :3].copy()
    alpha = rgba[:, :, 3] > 0
    rgb[~alpha] = bg_rgb
    if max(h, w) > max_dim:
        sc = float(max_dim) / float(max(h, w))
        rgb = cv2.resize(rgb, (max(16, int(round(w * sc))), max(16, int(round(h * sc)))), interpolation=cv2.INTER_AREA)
    ok, buf = cv2.imencode(".png", cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR))
    return bytes(buf.tobytes()) if ok else b""


def _render_clusters_grid_png(
    parts_info: list[tuple[str, np.ndarray, float | None]],
    max_tile: int = 240,
) -> bytes:
    """Render labeled grid showing all initial clusters before pairwise FFT-ICP merging."""
    if not parts_info:
        return b""
    cols = min(4, max(2, math.ceil(math.sqrt(len(parts_info)))))
    tile_h = max_tile + 28
    tiles: list[np.ndarray] = []
    for label, rgba, orient in parts_info:
        tile = np.full((tile_h, max_tile, 3), (15, 23, 42), dtype=np.uint8)
        rgb = rgba[:, :, :3].copy()
        rgb[rgba[:, :, 3] == 0] = (30, 41, 59)
        h, w = rgb.shape[:2]
        sc = min((max_tile - 12) / max(1, w), (max_tile - 12) / max(1, h))
        nw, nh = max(1, int(round(w * sc))), max(1, int(round(h * sc)))
        resized = cv2.resize(rgb, (nw, nh), interpolation=cv2.INTER_AREA)
        ox = (max_tile - nw) // 2
        oy = (max_tile - nh) // 2
        tile[oy : oy + nh, ox : ox + nw] = resized
        tag = f"{label} ({orient:.0f} deg)" if orient is not None else f"{label} (no OCR)"
        cv2.putText(tile, tag, (8, tile_h - 10), cv2.FONT_HERSHEY_SIMPLEX, 0.45, (226, 232, 240), 1, cv2.LINE_AA)
        tiles.append(tile)
    while len(tiles) % cols != 0:
        tiles.append(np.full((tile_h, max_tile, 3), (15, 23, 42), dtype=np.uint8))
    rows = [np.hstack(tiles[i : i + cols]) for i in range(0, len(tiles), cols)]
    grid_rgb = np.vstack(rows)
    ok, buf = cv2.imencode(".png", cv2.cvtColor(grid_rgb, cv2.COLOR_RGB2BGR))
    return bytes(buf.tobytes()) if ok else b""


def stitch_component_composites(
    component_clusters: list[tuple[str, list[SeamLayer], float | None]],
    canvas_w: int,
    canvas_h: int,
    *,
    seam_refine_px: int = 3,
    equalize_exposure: bool = True,
    feather_radius_px: float = 2.5,
    bridge_micro_gaps_px: int = 5,
    step_frames: list[tuple[str, str, str, bytes, dict[str, float]]] | None = None,
) -> np.ndarray:
    """Build per-component seamless assemblies and agglomeratively stitch multi-part clusters."""
    parts: list[tuple[int, np.ndarray, float | None, int]] = []
    part_labels: dict[int, str] = {}
    next_id = 0
    for cid, layers, orient_deg in component_clusters:
        if not layers:
            continue
        comp_rgba = build_seamless_rgba_composite(
            layers,
            canvas_w,
            canvas_h,
            seam_refine_px=seam_refine_px,
            equalize_exposure=equalize_exposure,
            feather_radius_px=feather_radius_px,
            bridge_micro_gaps_px=bridge_micro_gaps_px,
        )
        tight = crop_rgba_to_content(comp_rgba, padding_px=2)
        if orient_deg is not None:
            tight = _rotate_rgba_free(tight, -float(orient_deg))
        area_px = int(np.count_nonzero(tight[:, :, 3] > 0))
        if area_px > 0:
            frag_names = ",".join(l.fragment_id[:6] for l in layers)
            part_labels[next_id] = f"{cid} [{frag_names}]" if len(frag_names) <= 18 else f"{cid} ({len(layers)} pcs)"
            parts.append((next_id, tight, orient_deg, area_px))
            next_id += 1

    if not parts:
        return np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)

    if step_frames is not None:
        grid_png = _render_clusters_grid_png([(part_labels[p[0]], p[1], p[2]) for p in parts])
        if grid_png:
            step_frames.append(
                (
                    "clusters_initial",
                    f"Locked {len(parts)} Initial Cluster(s)",
                    "Each cluster is oriented upright (using reliable OCR or ruled lines) before pairwise FFT-ICP stitching.",
                    grid_png,
                    {"cluster_count": float(len(parts))},
                )
            )

    effective_bridge = max(bridge_micro_gaps_px, 6)
    pair_cache: dict[tuple[tuple[str, ...], tuple[str, ...]], tuple[float, np.ndarray, int, int, dict[str, float]] | None] = {}

    def _eval_pair_members(
        a: tuple[int, np.ndarray, float | None, int, tuple[str, ...]],
        b: tuple[int, np.ndarray, float | None, int, tuple[str, ...]],
    ):
        # Prefer larger / OCR-oriented part as base
        if (a[2] is not None, a[3]) < (b[2] is not None, b[3]):
            a, b = b, a
        key = (a[4], b[4])
        if key not in pair_cache:
            from app.rendering.contour_align import find_best_attachment_fft_icp

            both_oriented = (a[2] is not None) and (b[2] is not None)
            match = find_best_attachment_fft_icp(
                a[1],
                b[1],
                orient_prealigned=both_oriented,
                base_orient_deg=a[2],
                part_orient_deg=b[2],
                max_ov_ratio=0.022,
            )
            if match is None:
                pair_cache[key] = None
            else:
                part_rot, rdx, rdy, msc, metrics = match
                h1, w1 = a[1].shape[:2]
                h2, w2 = part_rot.shape[:2]
                bw = max(w1, rdx + w2) - min(0, rdx)
                bh = max(h1, rdy + h2) - min(0, rdy)
                fill = float(a[3] + b[3]) / float(max(1, bw * bh))
                rank = msc + fill * 180.0
                pair_cache[key] = (rank, part_rot, rdx, rdy, metrics)
        return (a, b, pair_cache[key])

    # Adaptive Beam Search width scaled dynamically by cluster count K (zero hardcoded piece counts)
    # Kept crisp (2x2 for K<=10, greedy for K>10) + wall-clock budget so 1-Click Auto-Assemble stays fast!
    import time as _time

    k_init = len(parts)
    beam_width = 2 if k_init <= 10 else 1
    branch_top_k = 2 if beam_width >= 2 else 1
    beam_deadline = _time.perf_counter() + 20.0

    # State representation: (cum_score, active_parts, history_frames, labels_map)
    # Each part tuple carries canonical sorted original cluster IDs so pair_cache hits across beam branches.
    init_parts = [(p[0], p[1], p[2], p[3], (part_labels[p[0]],)) for p in parts]
    beam_states: list[tuple[float, list[tuple[int, np.ndarray, float | None, int, tuple[str, ...]]], list[tuple[str, str, str, bytes, dict[str, float]]], dict[int, str], int]] = [
        (0.0, init_parts, [], dict(part_labels), next_id)
    ]

    def _state_objective(cum_sc: float, cur_parts: list[tuple[int, np.ndarray, float | None, int, tuple[str, ...]]]) -> float:
        if len(cur_parts) == 1:
            rgba = cur_parts[0][1]
            h, w = rgba.shape[:2]
            fg = int(np.count_nonzero(rgba[:, :, 3] > 0))
            fill = float(fg) / float(max(1, h * w))
            aspect = max(w / max(1, h), h / max(1, w))
            aspect_pen = max(0.0, (aspect - 2.6) * 260.0)
            return cum_sc + fill * 420.0 - aspect_pen
        return cum_sc

    # Merge step loop: every iteration shrinks cluster count by 1 across all active beam states
    for merge_num in range(1, k_init):
        next_states: dict[tuple[tuple[str, ...], ...], tuple[float, list[tuple[int, np.ndarray, float | None, int, tuple[str, ...]]], list[tuple[str, str, str, bytes, dict[str, float]]], dict[int, str], int]] = {}
        progressed = False

        for cum_sc, cur_parts, cur_frames, cur_labels, cur_next_id in beam_states:
            if len(cur_parts) <= 1:
                sig = tuple(sorted(p[4] for p in cur_parts))
                if sig not in next_states or _state_objective(cum_sc, cur_parts) > _state_objective(next_states[sig][0], next_states[sig][1]):
                    next_states[sig] = (cum_sc, cur_parts, cur_frames, cur_labels, cur_next_id)
                continue

            # Evaluate all distinct cluster pairs (reusing memoized FFT-ICP results)
            pair_cands: list[tuple[float, int, int, np.ndarray, int, int, dict[str, float], tuple[int, np.ndarray, float | None, int, tuple[str, ...]], tuple[int, np.ndarray, float | None, int, tuple[str, ...]]]] = []
            for i in range(len(cur_parts)):
                for j in range(i + 1, len(cur_parts)):
                    base_item, part_item, cached = _eval_pair_members(cur_parts[i], cur_parts[j])
                    if cached is None:
                        continue
                    rank, part_rot, rdx, rdy, metrics = cached
                    pair_cands.append((rank, i, j, part_rot, rdx, rdy, metrics, base_item, part_item))

            if not pair_cands:
                # Side-by-side non-overlapping fallback when remaining clusters cannot attach cleanly
                sig = tuple(sorted(p[4] for p in cur_parts))
                if sig not in next_states:
                    next_states[sig] = (cum_sc, cur_parts, cur_frames, cur_labels, cur_next_id)
                continue

            progressed = True
            pair_cands.sort(key=lambda item: -item[0])
            eff_k = 1 if _time.perf_counter() >= beam_deadline else branch_top_k
            # Always explore the #1 greedy pair first, plus top diverse alternative when budget allows
            for rank, idx_i, idx_j, part_rot, rdx, rdy, metrics, base_item, part_item in pair_cands[:eff_k]:
                merged_members = tuple(sorted(base_item[4] + part_item[4]))
                remove_set = {idx_i, idx_j}
                rem_parts = [p for k, p in enumerate(cur_parts) if k not in remove_set]
                cand_sig = tuple(sorted([p[4] for p in rem_parts] + [merged_members]))
                new_cum = cum_sc + rank
                # Skip strictly dominated duplicate cluster partitions before running blending
                if cand_sig in next_states and new_cum <= next_states[cand_sig][0]:
                    continue

                merged_rgba = _merge_two_composites(
                    base_item[1],
                    part_rot,
                    rdx,
                    rdy,
                    equalize_exposure=equalize_exposure,
                    feather_radius_px=feather_radius_px,
                    bridge_micro_gaps_px=effective_bridge,
                )
                merged_orient = base_item[2] if base_item[2] is not None else part_item[2]
                if merged_orient is not None:
                    merged_orient = 0.0
                merged_area = int(np.count_nonzero(merged_rgba[:, :, 3] > 0))
                new_labels = dict(cur_labels)
                lbl_a = new_labels.get(base_item[0], f"P{base_item[0]}")
                lbl_b = new_labels.get(part_item[0], f"P{part_item[0]}")
                new_labels[cur_next_id] = f"M{merge_num}"

                new_frames = list(cur_frames)
                if step_frames is not None:
                    snap_png = _encode_step_snapshot_png(merged_rgba)
                    if snap_png:
                        ang_v = metrics.get("angle_deg", 0.0)
                        ov_v = metrics.get("overlap_px", 0.0)
                        stk_v = metrics.get("stroke_hits", 0.0)
                        tt_v = metrics.get("torn_torn_px", 0.0)
                        ph_v = metrics.get("line_phase_score", 0.0)
                        ray_v = metrics.get("ray_hits", 0.0)
                        pk_v = metrics.get("pocket_px", 0.0)
                        sc_v = metrics.get("score", 0.0)
                        new_frames.append(
                            (
                                "merge_step",
                                f"Merge {merge_num}: {lbl_a} + {lbl_b}",
                                (
                                    f"Aligned at {ang_v:+.1f}° • torn-rim {tt_v:.0f} px • "
                                    f"phase {ph_v:+.2f} • rays {ray_v:.0f} • pocket {pk_v:.0f} px • "
                                    f"stroke {stk_v:.0f} • overlap {ov_v:.0f} px • score {sc_v:.1f}"
                                ),
                                snap_png,
                                metrics,
                            )
                        )

                new_parts = rem_parts + [(cur_next_id, merged_rgba, merged_orient, merged_area, merged_members)]
                next_states[cand_sig] = (new_cum, new_parts, new_frames, new_labels, cur_next_id + 1)

        if not next_states:
            break
        ranked_states = sorted(
            next_states.values(),
            key=lambda st: -_state_objective(st[0], st[1]),
        )
        beam_states = ranked_states[:beam_width]
        if not progressed:
            break

    # Pick winning state by final sheet objective (cumulative seam quality + rectangularity - extreme aspect)
    _, win_parts, win_frames, _, _ = max(beam_states, key=lambda st: _state_objective(st[0], st[1]))
    if step_frames is not None:
        step_frames.extend(win_frames)

    if len(win_parts) == 1:
        return win_parts[0][1]

    # Side-by-side non-overlapping fallback when remaining clusters cannot attach cleanly
    win_parts.sort(key=lambda item: -item[3])
    base_rgba = win_parts[0][1]
    for _, p_rgba, _, _, _ in win_parts[1:]:
        h1, w1 = base_rgba.shape[:2]
        h2, w2 = p_rgba.shape[:2]
        out_w, out_h = w1 + w2 + 24, max(h1, h2)
        canvas = np.zeros((out_h, out_w, 4), dtype=np.uint8)
        canvas[:h1, :w1] = base_rgba
        canvas[:h2, w1 + 24 : w1 + 24 + w2] = p_rgba
        base_rgba = canvas
    return base_rgba


def stitch_multiseed_region_growing(
    raw_items: list[tuple[str, list[SeamLayer], float | None]],
    canvas_w: int,
    canvas_h: int,
    *,
    seam_refine_px: int = 3,
    equalize_exposure: bool = True,
    feather_radius_px: float = 2.5,
    bridge_micro_gaps_px: int = 5,
    step_frames: list[tuple[str, str, str, bytes, dict[str, float]]] | None = None,
    max_total_seconds: float = 55.0,
) -> np.ndarray:
    """Option B: Multi-Seed Iterative Region-Growing across raw N pieces (written-first, blank-last).

    Tries the top cue-rich anchor seeds (3 for N<=10, 2 for N<=20, 1 for N>20), grows one unified
    page by repeatedly attaching the single best-matching remaining piece using all contour_align v2
    signals (torn rim, left-margin guard, ruled-line phase, diagonal ink rays, text baseline, wide
    pocket penalty), and returns the highest-scoring compact page.
    """
    import time as _time
    from app.rendering.contour_align import extract_surface_features, find_best_attachment_fft_icp

    t_start = _time.perf_counter()
    deadline = t_start + max(15.0, float(max_total_seconds))

    pieces: list[dict[str, object]] = []
    for label, layers, orient_deg in raw_items:
        if not layers:
            continue
        comp_rgba = build_seamless_rgba_composite(
            layers,
            canvas_w,
            canvas_h,
            seam_refine_px=seam_refine_px,
            equalize_exposure=equalize_exposure,
            feather_radius_px=feather_radius_px,
            bridge_micro_gaps_px=bridge_micro_gaps_px,
        )
        tight = crop_rgba_to_content(comp_rgba, padding_px=2)
        if orient_deg is not None:
            tight = _rotate_rgba_free(tight, -float(orient_deg))
        fg = tight[:, :, 3] > 0
        area = int(np.count_nonzero(fg))
        if area <= 0:
            continue

        bgr = cv2.cvtColor(tight[:, :, :3], cv2.COLOR_RGB2BGR)
        feat = extract_surface_features(bgr, fg, extract_rays=True)
        text_ink = feat.stroke_mask & (~feat.line_mask)
        ink_density = float(np.count_nonzero(text_ink)) / float(max(1, area))
        torn_px = int(np.count_nonzero(feat.torn_rim_mask))
        ray_cnt = len(feat.ink_rays)
        has_ocr = orient_deg is not None
        is_rich = has_ocr or (ink_density >= 0.022) or (ray_cnt >= 1)
        richness = (
            (220.0 if has_ocr else 0.0)
            + min(180.0, ink_density * 2600.0)
            + min(180.0, float(ray_cnt) * 55.0)
            + min(140.0, float(torn_px) * 0.22)
            + (90.0 if feat.has_left_margin_cue else 0.0)
            + min(90.0, float(area) / 1400.0)
        )
        pieces.append(
            {
                "id": len(pieces),
                "label": label,
                "rgba": tight,
                "orient": orient_deg,
                "area": area,
                "ink_density": ink_density,
                "ray_cnt": ray_cnt,
                "is_rich": is_rich,
                "richness": richness,
            }
        )

    if not pieces:
        return np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)
    if len(pieces) == 1:
        return pieces[0]["rgba"]  # type: ignore[return-value]

    # Sort descending by cue richness: rich anchor seeds first, blank scraps last
    pieces.sort(key=lambda p: -float(p["richness"]))  # type: ignore[arg-type]
    n_pieces = len(pieces)
    num_seeds = min(n_pieces, 3 if n_pieces <= 10 else (2 if n_pieces <= 20 else 1))
    effective_bridge = max(bridge_micro_gaps_px, 6)

    # Memoize FFT-ICP alignments keyed by (sorted member labels in growing composite, piece id)
    pair_cache: dict[tuple[tuple[str, ...], int], tuple[np.ndarray, int, int, float, dict[str, float]] | None] = {}

    if step_frames is not None:
        grid_png = _render_clusters_grid_png(
            [(str(p["label"]), p["rgba"], p["orient"]) for p in pieces]  # type: ignore[misc]
        )
        if grid_png:
            rich_cnt = sum(1 for p in pieces if p["is_rich"])
            step_frames.append(
                (
                    "clusters_initial",
                    f"Loaded {n_pieces} Raw Piece(s) ({rich_cnt} cue-rich)",
                    "Option B Multi-Seed Region-Growing: tries top anchor seeds, attaches written pieces first and blank scraps last.",
                    grid_png,
                    {"cluster_count": float(n_pieces), "rich_count": float(rich_cnt)},
                )
            )

    best_overall: tuple[float, str, np.ndarray, list[tuple[str, str, str, bytes, dict[str, float]]]] | None = None

    for seed_rank in range(num_seeds):
        if seed_rank > 0 and _time.perf_counter() >= deadline:
            break

        seed = pieces[seed_rank]
        growing_rgba: np.ndarray = seed["rgba"]  # type: ignore[assignment]
        growing_orient: float | None = seed["orient"]  # type: ignore[assignment]
        if growing_orient is not None:
            growing_orient = 0.0
        growing_members: tuple[str, ...] = (str(seed["label"]),)
        remaining = [p for i, p in enumerate(pieces) if i != seed_rank]

        cum_score = 0.0
        total_pocket_px = 0.0
        total_ray_misses = 0.0
        unmatched_pieces: list[dict[str, object]] = []
        seed_frames: list[tuple[str, str, str, bytes, dict[str, float]]] = []

        if step_frames is not None:
            seed_snap = _encode_step_snapshot_png(growing_rgba)
            if seed_snap:
                seed_frames.append(
                    (
                        "merge_step",
                        f"Seed Anchor: {seed['label']}",
                        f"Started region-growing from {seed['label']} (richness {float(seed['richness']):.0f}, rays {int(seed['ray_cnt'])}).",
                        seed_snap,
                        {"richness": float(seed["richness"]), "ray_cnt": float(seed["ray_cnt"])},
                    )
                )

        step_num = 1
        while remaining:
            rich_rem = [p for p in remaining if p["is_rich"]]
            # Stage 1 attaches cue-rich / written pieces first; Stage 2 places blank scraps into leftover notches
            pool = rich_rem if rich_rem else remaining
            best_choice: tuple[float, int, np.ndarray, int, int, float, dict[str, float]] | None = None

            for p in pool:
                pid = int(p["id"])  # type: ignore[arg-type]
                key = (growing_members, pid)
                if key not in pair_cache:
                    both_oriented = (growing_orient is not None) and (p["orient"] is not None)
                    pair_cache[key] = find_best_attachment_fft_icp(
                        growing_rgba,
                        p["rgba"],  # type: ignore[arg-type]
                        orient_prealigned=both_oriented,
                        base_orient_deg=growing_orient,
                        part_orient_deg=p["orient"],  # type: ignore[arg-type]
                        max_ov_ratio=0.024,
                    )
                match = pair_cache[key]
                if match is None:
                    continue
                p_rot, rdx, rdy, msc, metrics = match
                h1, w1 = growing_rgba.shape[:2]
                h2, w2 = p_rot.shape[:2]
                bw = max(w1, rdx + w2) - min(0, rdx)
                bh = max(h1, rdy + h2) - min(0, rdy)
                fg_union = int(np.count_nonzero(growing_rgba[:, :, 3] > 0)) + int(p["area"])  # type: ignore[arg-type]
                fill = float(fg_union) / float(max(1, bw * bh))
                # Mild preference for keeping sheet compact while trusting v2 seam score (margins + phase + rays + pocket)
                rank = msc + fill * 220.0
                if best_choice is None or rank > best_choice[0]:
                    best_choice = (rank, pid, p_rot, rdx, rdy, msc, metrics)

            if best_choice is None:
                # If only rich pool failed, fall back to blank pool; else defer remaining cleanly
                if pool is rich_rem and len(remaining) > len(rich_rem):
                    for rp in rich_rem:
                        unmatched_pieces.append(rp)
                    remaining = [p for p in remaining if not p["is_rich"]]
                    continue
                unmatched_pieces.extend(remaining)
                break

            rank, pick_pid, p_rot, rdx, rdy, msc, metrics = best_choice
            picked = next(p for p in remaining if int(p["id"]) == pick_pid)  # type: ignore[arg-type]

            growing_rgba = _merge_two_composites(
                growing_rgba,
                p_rot,
                rdx,
                rdy,
                equalize_exposure=equalize_exposure,
                feather_radius_px=feather_radius_px,
                bridge_micro_gaps_px=effective_bridge,
            )
            if growing_orient is None and picked["orient"] is not None:
                growing_orient = 0.0
            growing_members = tuple(sorted(growing_members + (str(picked["label"]),)))
            remaining = [p for p in remaining if int(p["id"]) != pick_pid]  # type: ignore[arg-type]

            cum_score += float(msc)
            total_pocket_px += float(metrics.get("pocket_px", 0.0))
            total_ray_misses += float(metrics.get("ray_misses", 0.0))

            if step_frames is not None:
                snap = _encode_step_snapshot_png(growing_rgba)
                if snap:
                    ang_v = metrics.get("angle_deg", 0.0)
                    tt_v = metrics.get("torn_torn_px", 0.0)
                    ph_v = metrics.get("line_phase_score", 0.0)
                    ray_v = metrics.get("ray_hits", 0.0)
                    pk_v = metrics.get("pocket_px", 0.0)
                    ov_v = metrics.get("overlap_px", 0.0)
                    stk_v = metrics.get("stroke_hits", 0.0)
                    seed_frames.append(
                        (
                            "merge_step",
                            f"Step {step_num}: + {picked['label']}",
                            (
                                f"Aligned at {ang_v:+.1f}° • torn-rim {tt_v:.0f} px • "
                                f"phase {ph_v:+.2f} • rays {ray_v:.0f} • stroke {stk_v:.0f} • "
                                f"pocket {pk_v:.0f} px • overlap {ov_v:.0f} px • score {msc:.1f}"
                            ),
                            snap,
                            metrics,
                        )
                    )
            step_num += 1

        # Fallback append any truly unattachable piece side-by-side so zero pixels are ever lost
        for up in unmatched_pieces:
            p_rgba = up["rgba"]  # type: ignore[assignment]
            h1, w1 = growing_rgba.shape[:2]
            h2, w2 = p_rgba.shape[:2]
            out_w, out_h = w1 + w2 + 24, max(h1, h2)
            canvas = np.zeros((out_h, out_w, 4), dtype=np.uint8)
            canvas[:h1, :w1] = growing_rgba
            canvas[:h2, w1 + 24 : w1 + 24 + w2] = p_rgba
            growing_rgba = canvas

        # Evaluate full assembled page quality
        gh, gw = growing_rgba.shape[:2]
        fg_total = int(np.count_nonzero(growing_rgba[:, :, 3] > 0))
        fill_final = float(fg_total) / float(max(1, gh * gw))
        aspect = max(gw / max(1, gh), gh / max(1, gw))
        aspect_pen = max(0.0, (aspect - 2.4) * 320.0)
        unmatched_pen = float(len(unmatched_pieces)) * 600.0
        final_obj = (
            cum_score
            + fill_final * 720.0
            - aspect_pen
            - unmatched_pen
            - total_ray_misses * 90.0
            - total_pocket_px * 0.45
        )
        if best_overall is None or final_obj > best_overall[0]:
            best_overall = (final_obj, str(seed["label"]), growing_rgba, seed_frames)

    assert best_overall is not None
    if step_frames is not None:
        step_frames.extend(best_overall[3])
    return best_overall[2]

