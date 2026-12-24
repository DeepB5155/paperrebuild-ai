"""Meaningful piece straightening and upright orientation for V2 (100% local, zero API key).

Strategy:
1. Fine tilt leveling (mod 180 deg) from dominant ruled/table lines (reusing contour_align),
   with fallback to OCR text baseline angle or longest straight outer sheet edge.
2. Upright direction (0 vs 180, plus 90/270 when lines are absent or OCR is weak) using
   local PP-OCRv4 ONNX (rapidocr_onnxruntime) scored by confidence, horizontal box alignment,
   and offline English + custom dictionary hits.
3. Full-resolution border-safe RGBA rotation + tight crop, preserving original pixels when
   |angle| < 0.4 deg.
"""

from __future__ import annotations

import math
import re
import time
from dataclasses import dataclass

import cv2
import numpy as np

from app.matching.language_matching import _load_dictionary
from app.ocr.text_alignment import compute_box_orientation, dominant_text_orientation
from app.rendering.contour_align import _detect_dominant_ruled_lines

_ALPHA_TOKEN_RE = re.compile(r"[A-Za-z]+")
_ALNUM_RE = re.compile(r"[A-Za-z0-9]")

# Lazily loaded OCR engine (avoids circular import through app.ocr.__init__)
_ocr_engine = None
_ocr_init_attempted = False


def _get_local_ocr():
    """Return initialized RapidOCR/PaddleOCR wrapper or None if unavailable."""
    global _ocr_engine, _ocr_init_attempted
    if _ocr_init_attempted:
        return _ocr_engine
    _ocr_init_attempted = True
    try:
        # Import feature_extraction first to avoid app.ocr.__init__ circular import
        import app.feature_extraction  # noqa: F401
        from app.ocr.paddle_engine import get_ocr_engine

        eng = get_ocr_engine()
        if eng.is_available:
            _ocr_engine = eng
    except Exception:
        _ocr_engine = None
    return _ocr_engine


def _wrap_180(deg: float) -> float:
    """Wrap any angle into (-180, 180]."""
    val = ((deg + 180.0) % 360.0) - 180.0
    if val <= -180.0:
        val += 360.0
    return float(val)


def _fold_90(deg: float) -> float:
    """Fold an undirected line angle in [0, 180) into (-90, 90]."""
    val = deg % 180.0
    if val > 90.0:
        val -= 180.0
    return float(val)


def _rgba_to_white_bgr(rgba: np.ndarray, pad: int = 20) -> tuple[np.ndarray, np.ndarray]:
    """Composite RGBA onto pure white BGR with optional white border for clean detection/OCR."""
    h, w = rgba.shape[:2]
    alpha = rgba[:, :, 3]
    fg_mask = alpha >= 96

    rgb = rgba[:, :, :3].astype(np.float32)
    a_f = (alpha.astype(np.float32) / 255.0)[:, :, None]
    comp_rgb = np.clip(rgb * a_f + 255.0 * (1.0 - a_f), 0, 255).astype(np.uint8)
    bgr = cv2.cvtColor(comp_rgb, cv2.COLOR_RGB2BGR)

    if pad > 0:
        bgr = cv2.copyMakeBorder(bgr, pad, pad, pad, pad, cv2.BORDER_CONSTANT, value=(255, 255, 255))
        fg_mask = cv2.copyMakeBorder(
            fg_mask.astype(np.uint8), pad, pad, pad, pad, cv2.BORDER_CONSTANT, value=0
        ) > 0
    return bgr, fg_mask


def _resize_for_ocr(bgr: np.ndarray, max_dim: int = 960) -> np.ndarray:
    """Downscale only the temporary OCR probe image for fast CPU scoring."""
    h, w = bgr.shape[:2]
    if max(h, w) <= max_dim:
        return bgr
    scale = float(max_dim) / float(max(h, w))
    nw = max(16, int(round(w * scale)))
    nh = max(16, int(round(h * scale)))
    return cv2.resize(bgr, (nw, nh), interpolation=cv2.INTER_AREA)


def rotate_rgba_preserve_full(
    rgba: np.ndarray,
    angle_deg: float,
    padding_px: int = 6,
) -> np.ndarray:
    """Rotate RGBA counter-clockwise by angle_deg with zero clipping and clean edge colors.

    Fills RGB behind transparent pixels with white/paper median before warping so dark
    transparent RGB values never create dark halos along paper borders.
    """
    angle = _wrap_180(angle_deg)
    h, w = rgba.shape[:2]
    if abs(angle) < 0.4:
        return rgba.copy()

    alpha = rgba[:, :, 3]
    fg = alpha >= 96
    if int(np.count_nonzero(fg)) > 0:
        fill_rgb = np.median(rgba[:, :, :3][fg], axis=0).astype(np.uint8)
    else:
        fill_rgb = np.array([245, 245, 245], dtype=np.uint8)

    rgb_clean = rgba[:, :, :3].copy()
    rgb_clean[~fg] = fill_rgb

    rad = math.radians(angle)
    cos_a = abs(math.cos(rad))
    sin_a = abs(math.sin(rad))
    new_w = max(1, int(math.ceil(h * sin_a + w * cos_a)))
    new_h = max(1, int(math.ceil(h * cos_a + w * sin_a)))

    mat = cv2.getRotationMatrix2D((w * 0.5, h * 0.5), angle, 1.0)
    mat[0, 2] += (new_w * 0.5) - (w * 0.5)
    mat[1, 2] += (new_h * 0.5) - (h * 0.5)

    rot_rgb = cv2.warpAffine(
        rgb_clean,
        mat,
        (new_w, new_h),
        flags=cv2.INTER_CUBIC,
        borderMode=cv2.BORDER_CONSTANT,
        borderValue=(int(fill_rgb[0]), int(fill_rgb[1]), int(fill_rgb[2])),
    )
    rot_a = cv2.warpAffine(
        alpha,
        mat,
        (new_w, new_h),
        flags=cv2.INTER_LINEAR,
        borderMode=cv2.BORDER_CONSTANT,
        borderValue=0,
    )

    out = np.dstack([rot_rgb, rot_a])
    ys, xs = np.where(rot_a > 16)
    if ys.size == 0 or xs.size == 0:
        return out

    x0 = max(0, int(xs.min()) - padding_px)
    y0 = max(0, int(ys.min()) - padding_px)
    x1 = min(new_w, int(xs.max()) + 1 + padding_px)
    y1 = min(new_h, int(ys.max()) + 1 + padding_px)
    return out[y0:y1, x0:x1].copy()


def _detect_straight_edge_axis(fg_mask: np.ndarray) -> float | None:
    """Fallback tilt angle in (-90, 90] from dominant long straight outer contour edges."""
    contours, _ = cv2.findContours(fg_mask.astype(np.uint8), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    if not contours:
        return None
    largest = max(contours, key=cv2.contourArea)
    h, w = fg_mask.shape
    peri = cv2.arcLength(largest, True)
    approx = cv2.approxPolyDP(largest, max(2.0, peri * 0.008), True)
    pts = approx[:, 0, :].astype(np.float64)
    if len(pts) < 3:
        return None

    min_seg = max(24.0, float(max(h, w)) * 0.16)
    hist = np.zeros(90, dtype=np.float64)  # 0..89 mod 90 (sheet H/V axes)
    weighted_segs: list[tuple[float, float]] = []

    for i in range(len(pts)):
        p0 = pts[i]
        p1 = pts[(i + 1) % len(pts)]
        dx = float(p1[0] - p0[0])
        dy = float(p1[1] - p0[1])
        ln = math.hypot(dx, dy)
        if ln < min_seg:
            continue
        ang90 = math.degrees(math.atan2(dy, dx)) % 90.0
        weighted_segs.append((ln, ang90))
        b = int(round(ang90)) % 90
        for off, wt in ((-2, 0.25), (-1, 0.65), (0, 1.0), (1, 0.65), (2, 0.25)):
            hist[(b + off) % 90] += ln * wt

    if not weighted_segs or float(hist.max()) < min_seg * 1.1:
        return None

    peak = int(np.argmax(hist))
    aligned = [
        (ln, a)
        for ln, a in weighted_segs
        if min(abs(a - peak), 90.0 - abs(a - peak)) <= 5.0
    ]
    if not aligned:
        return None

    sin4 = sum(ln * math.sin(math.radians(4.0 * a)) for ln, a in aligned)
    cos4 = sum(ln * math.cos(math.radians(4.0 * a)) for ln, a in aligned)
    axis90 = (0.25 * math.degrees(math.atan2(sin4, cos4))) % 90.0
    return _fold_90(axis90)


@dataclass
class _OcrProbeScore:
    angle_deg: float
    total_score: float
    dict_hits: int
    char_count: int
    avg_conf: float
    cls_upright_bias: float
    text_snippet: str
    box_angles: list[float]
    box_confs: list[float]


def _crop_quad_for_cls(bgr: np.ndarray, box: list[list[float]]) -> np.ndarray | None:
    """Extract an axis-aligned rectangular crop for the PP-OCR 0/180 angle classifier."""
    pts = np.asarray(box, dtype=np.float32)
    if pts.shape != (4, 2):
        return None
    h_img, w_img = bgr.shape[:2]
    x0 = max(0, int(np.floor(pts[:, 0].min())))
    y0 = max(0, int(np.floor(pts[:, 1].min())))
    x1 = min(w_img, int(np.ceil(pts[:, 0].max())))
    y1 = min(h_img, int(np.ceil(pts[:, 1].max())))
    if (x1 - x0) < 12 or (y1 - y0) < 8:
        return None
    return bgr[y0:y1, x0:x1].copy()


def _run_ocr_no_autoflip(eng, probe: np.ndarray) -> tuple[list[tuple[list[list[float]], str, float]], float]:
    """Run OCR with 180-deg auto-flip DISABLED and separately measure upright text_cls bias.

    Returns (items, cls_upright_bias) where cls_upright_bias is in [-1.0, +1.0]:
    +1.0 = classifier strongly believes text lines are upright (0 deg)
    -1.0 = classifier strongly believes text lines are upside down (180 deg)
    """
    if getattr(eng, "_backend_name", "") == "paddleocr_onnx_ppocrv4" and getattr(eng, "_engine", None) is not None:
        raw_engine = eng._engine
        raw_res, _ = raw_engine(probe, use_cls=False)
        if not raw_res:
            return [], 0.0

        items: list[tuple[list[list[float]], str, float]] = []
        cls_crops: list[np.ndarray] = []
        cls_weights: list[float] = []
        for entry in raw_res:
            box, text, conf = entry[0], str(entry[1]), float(entry[2])
            pts = [[round(float(pt[0]), 2), round(float(pt[1]), 2)] for pt in box]
            items.append((pts, text, conf))
            _, box_ang, _ = compute_box_orientation(pts)
            if abs(box_ang) <= 45.0:
                crop = _crop_quad_for_cls(probe, pts)
                if crop is not None:
                    cls_crops.append(crop)
                    cls_weights.append(float(max(crop.shape[1], 1)))

        cls_bias = 0.0
        if cls_crops and getattr(raw_engine, "text_cls", None) is not None:
            try:
                _, cls_res, _ = raw_engine.text_cls(cls_crops)
                w_sum = 0.0
                v_sum = 0.0
                for res_item, wt in zip(cls_res, cls_weights):
                    label = str(res_item[0])
                    prob = float(res_item[1])
                    signed = prob if label == "0" else -prob
                    v_sum += signed * wt
                    w_sum += wt
                if w_sum > 0:
                    cls_bias = float(v_sum / w_sum)
            except Exception:
                cls_bias = 0.0
        return items, cls_bias

    # Fallback for non-RapidOCR backends
    return eng.recognize(probe), 0.0


def _score_single_orientation(rgba: np.ndarray, angle_deg: float, words: frozenset[str]) -> _OcrProbeScore:
    """Rotate a piece to angle_deg and score how readable and upright its OCR text is."""
    eng = _get_local_ocr()
    if eng is None:
        return _OcrProbeScore(angle_deg, 0.0, 0, 0, 0.0, 0.0, "", [], [])

    rot = rotate_rgba_preserve_full(rgba, angle_deg, padding_px=6)
    bgr, _ = _rgba_to_white_bgr(rot, pad=24)
    probe = _resize_for_ocr(bgr, max_dim=960)

    try:
        items, cls_bias = _run_ocr_no_autoflip(eng, probe)
    except Exception:
        return _OcrProbeScore(angle_deg, 0.0, 0, 0, 0.0, 0.0, "", [], [])

    if not items:
        return _OcrProbeScore(angle_deg, 0.0, 0, 0, 0.0, cls_bias, "", [], [])

    total = 0.0
    dict_hits = 0
    char_count = 0
    conf_sum = 0.0
    conf_n = 0
    snippets: list[str] = []
    box_angles: list[float] = []
    box_confs: list[float] = []

    for box, text, conf in items:
        clean = text.strip()
        if not clean:
            continue
        _, box_ang, _ = compute_box_orientation(box)
        abs_ang = abs(box_ang)

        # Penalize/ignore boxes that aren't reading horizontally left-to-right
        if abs_ang > 55.0:
            continue
        horiz_factor = 1.0 if abs_ang <= 20.0 else 0.55

        alnum = _ALNUM_RE.findall(clean)
        if not alnum:
            continue
        n_alnum = len(alnum)

        # Core readability score (confidence-weighted characters)
        if conf >= 0.30:
            base = float(n_alnum) * float(conf) * horiz_factor
            if conf >= 0.72:
                base *= 1.35
            total += base
            char_count += n_alnum
            conf_sum += float(conf)
            conf_n += 1
            if abs_ang <= 25.0:
                box_angles.append(box_ang)
                box_confs.append(float(conf))

        # Dictionary hit bonus: strongest signal for upright vs upside-down text!
        for tok in _ALPHA_TOKEN_RE.findall(clean):
            low = tok.lower()
            if len(low) >= 2 and low in words:
                total += 2.8 * len(low) * max(conf, 0.35) * horiz_factor
                dict_hits += 1
            elif len(low) >= 4:
                # Partial cut word prefix/suffix check against dictionary
                if any(w.startswith(low) or w.endswith(low) for w in words if len(w) > len(low)):
                    total += 0.65 * len(low) * max(conf, 0.35) * horiz_factor

        if conf >= 0.40 and len(snippets) < 6:
            snippets.append(clean)

    # Blend the dedicated 0/180 text_cls classifier vote cleanly into the score
    # ONLY when real text characters were actually recognized (never trigger on blank ruled paper).
    if char_count > 0:
        cls_weight = min(18.0, max(3.5, float(char_count) * 0.70))
        total += cls_bias * cls_weight

    avg_conf = (conf_sum / conf_n) if conf_n > 0 else 0.0
    snippet = " | ".join(snippets)
    if len(snippet) > 120:
        snippet = snippet[:117] + "..."

    return _OcrProbeScore(
        angle_deg=_wrap_180(angle_deg),
        total_score=round(total, 3),
        dict_hits=dict_hits,
        char_count=char_count,
        avg_conf=round(avg_conf, 3),
        cls_upright_bias=round(cls_bias, 3),
        text_snippet=snippet,
        box_angles=box_angles,
        box_confs=box_confs,
    )


@dataclass
class StraightenResult:
    """Result of automatic meaningful rotation/straightening for one piece."""

    rotated_rgba: np.ndarray
    angle_applied_deg: float
    confidence: float
    method: str
    reason: str
    detected_text: str
    ruled_line_angle_deg: float | None
    dict_word_hits: int
    needs_review: bool
    processing_ms: float


def straighten_piece_rgba(
    rgba: np.ndarray,
    *,
    allow_fine_skew: bool = True,
) -> StraightenResult:
    """Find the most meaningful upright horizontal rotation for a single transparent piece."""
    t0 = time.perf_counter()
    words, _ = _load_dictionary()
    ocr_available = _get_local_ocr() is not None

    # Stage 1: Detect dominant ruled lines (fast, accurate +-0.2 deg, works even on blank pieces!)
    bgr_for_lines, fg_for_lines = _rgba_to_white_bgr(rgba, pad=6)
    line_axis_raw, _, _ = _detect_dominant_ruled_lines(bgr_for_lines, fg_for_lines)
    ruled_tilt: float | None = _fold_90(line_axis_raw) if line_axis_raw is not None else None

    # Stage 2: Choose candidate angles (OpenCV CCW deg to apply to original piece)
    if ruled_tilt is not None:
        base = ruled_tilt if allow_fine_skew else float(round(ruled_tilt / 90.0) * 90.0)
        candidates = [_wrap_180(base), _wrap_180(base + 180.0)]
    else:
        candidates = [0.0, 90.0, 180.0, -90.0]

    # Deduplicate near-identical angles
    unique_cands: list[float] = []
    for c in candidates:
        if all(abs(_wrap_180(c - u)) > 2.0 for u in unique_cands):
            unique_cands.append(c)

    scores: list[_OcrProbeScore] = []
    if ocr_available:
        scores = [_score_single_orientation(rgba, ang, words) for ang in unique_cands]
        # Safety net: if ruled lines gave weak OCR, check +-90 ONLY as fallback,
        # requiring genuinely strong horizontal text (dict hit or >=5 confident chars)
        # so a tiny misread perpendicular to real ruled lines can never rotate a piece 90 deg wrong.
        if ruled_tilt is not None and max((s.total_score for s in scores), default=0.0) < 2.2:
            extra_cands = [_wrap_180(candidates[0] + 90.0), _wrap_180(candidates[0] - 90.0)]
            for ang in extra_cands:
                if all(abs(_wrap_180(ang - s.angle_deg)) > 2.0 for s in scores):
                    extra_score = _score_single_orientation(rgba, ang, words)
                    if extra_score.dict_hits >= 1 or (
                        extra_score.char_count >= 5 and extra_score.avg_conf >= 0.60
                    ):
                        scores.append(extra_score)

    scores.sort(key=lambda s: (s.total_score, s.dict_hits, s.char_count), reverse=True)
    best_ocr = scores[0] if scores else None
    second_ocr = scores[1] if len(scores) > 1 else None

    # Decide final angle & explanation
    has_strong_text = best_ocr is not None and best_ocr.total_score >= 1.5
    chosen_angle = 0.0
    confidence = 0.20
    method = "unchanged"
    reason = "No clear text or line cue detected — kept original angle."
    detected_text = ""
    dict_hits = 0
    needs_review = True

    if has_strong_text and best_ocr is not None:
        chosen_angle = best_ocr.angle_deg
        detected_text = best_ocr.text_snippet
        dict_hits = best_ocr.dict_hits
        second_score = second_ocr.total_score if second_ocr is not None else 0.0
        gap = max(0.0, best_ocr.total_score - max(0.0, second_score))
        margin = gap / max(best_ocr.total_score, 1e-6)
        if second_score < 0.0 and best_ocr.total_score > 0.0:
            margin = min(1.0, margin + 0.25)
        confidence = min(0.99, 0.50 + 0.49 * max(0.0, min(1.0, margin)))

        # If no ruled lines, fine-deskew using OCR baseline angle (if meaningful)
        if ruled_tilt is None and allow_fine_skew and best_ocr.box_angles:
            fine_skew = dominant_text_orientation(best_ocr.box_angles, best_ocr.box_confs)
            if 1.2 <= abs(fine_skew) <= 35.0:
                chosen_angle = _wrap_180(chosen_angle + fine_skew)

        if ruled_tilt is not None:
            method = "ocr_and_ruled_lines"
            reason = (
                f"Ruled lines leveled ({ruled_tilt:+.1f}°) and upright text verified "
                f"({dict_hits} dictionary word(s), {best_ocr.avg_conf * 100:.0f}% OCR conf)."
            )
        else:
            method = "ocr_upright"
            reason = (
                f"Upright text detected ({dict_hits} dictionary word(s), "
                f"{best_ocr.avg_conf * 100:.0f}% OCR conf)."
            )
        needs_review = margin < 0.22 or best_ocr.total_score < 3.0

    elif ruled_tilt is not None:
        # Blank or unreadable ruled piece: pick whichever horizontal orientation requires less turn
        a0 = _wrap_180(ruled_tilt if allow_fine_skew else float(round(ruled_tilt / 90.0) * 90.0))
        a1 = _wrap_180(a0 + 180.0)
        chosen_angle = a0 if abs(a0) <= abs(a1) else a1
        # If there was a tiny OCR trace that favors one side slightly, prefer it
        if best_ocr is not None and best_ocr.total_score >= 0.4 and second_ocr is not None:
            if best_ocr.total_score > second_ocr.total_score * 1.4:
                chosen_angle = best_ocr.angle_deg
                detected_text = best_ocr.text_snippet
                dict_hits = best_ocr.dict_hits
        confidence = 0.50
        method = "ruled_lines_only"
        reason = "Ruled lines leveled horizontally; no readable text found to confirm top vs bottom — review if upside down."
        needs_review = True

    else:
        # Fallback: straight outer sheet edge
        edge_axis = _detect_straight_edge_axis(fg_for_lines) if allow_fine_skew else None
        if edge_axis is not None and abs(edge_axis) >= 1.5:
            chosen_angle = _wrap_180(edge_axis)
            confidence = 0.35
            method = "straight_edge"
            reason = "Aligned to dominant straight outer edge; no text or ruled lines found — review orientation."
            needs_review = True
        else:
            chosen_angle = 0.0
            confidence = 0.15
            method = "unchanged"
            reason = "No ruled lines or readable text found — kept as cut."
            needs_review = True

    if abs(chosen_angle) < 0.4:
        chosen_angle = 0.0

    rotated = rotate_rgba_preserve_full(rgba, chosen_angle, padding_px=6)
    elapsed_ms = (time.perf_counter() - t0) * 1000.0

    return StraightenResult(
        rotated_rgba=rotated,
        angle_applied_deg=round(chosen_angle, 2),
        confidence=round(confidence, 3),
        method=method,
        reason=reason,
        detected_text=detected_text,
        ruled_line_angle_deg=round(ruled_tilt, 2) if ruled_tilt is not None else None,
        dict_word_hits=dict_hits,
        needs_review=needs_review,
        processing_ms=round(elapsed_ms, 1),
    )
