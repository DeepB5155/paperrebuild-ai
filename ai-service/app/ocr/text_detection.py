"""Masked OCR execution and explicit uncertainty/failure reporting."""

from __future__ import annotations

import cv2
import numpy as np

from app.feature_extraction.models import OcrResult, OcrTextBox
from app.ocr.paddle_engine import PaddleOcrEngine, get_ocr_engine
from app.ocr.text_alignment import compute_box_orientation, dominant_text_orientation

OCR_LIMITATIONS_NOTE = (
    "OCR uses PaddleOCR PP-OCRv4 printed-text models as supporting evidence only. "
    "Handwriting, cursive notes, heavy blur, extreme skew, damaged characters, or small fragments "
    "may yield incomplete text or low confidence. Source pixels are never redrawn from OCR."
)


def prepare_masked_ocr_canvas(rgb: np.ndarray, mask: np.ndarray) -> np.ndarray:
    """Composite masked fragment pixels onto a clean white sheet without mutating inputs."""
    fg = mask > 0
    white_canvas = np.full_like(rgb, 255, dtype=np.uint8)
    composited = np.where(fg[:, :, None], rgb, white_canvas)
    # Add light padding around crop so text right near fragment boundaries has margin for PP-OCR detector
    padded = cv2.copyMakeBorder(composited, 24, 24, 24, 24, cv2.BORDER_CONSTANT, value=(255, 255, 255))
    return cv2.cvtColor(padded, cv2.COLOR_RGB2BGR)


def _map_rotated_box_back(
    poly: list[list[float]],
    rot_cw_deg: int,
    orig_w: int,
    orig_h: int,
    pad: int = 24,
) -> list[list[float]]:
    """Map box coordinates from a 90-deg-multiple rotated padded image back to original fragment coords."""
    mapped: list[list[float]] = []
    for rx, ry in poly:
        if rot_cw_deg == 90:
            ox, oy = ry, (orig_h - 1.0) - rx
        elif rot_cw_deg == 180:
            ox, oy = (orig_w - 1.0) - rx, (orig_h - 1.0) - ry
        elif rot_cw_deg == 270:
            ox, oy = (orig_w - 1.0) - ry, rx
        else:
            ox, oy = rx, ry
        mapped.append([round(max(0.0, ox - pad), 2), round(max(0.0, oy - pad), 2)])
    return mapped


def _enhance_handwriting_for_ocr(bgr: np.ndarray) -> np.ndarray:
    """Flatten uneven shadows, pop blue/dark ink over faint ruled lines, and sharpen softly."""
    h, w = bgr.shape[:2]
    scale_up = 2.0 if max(h, w) < 620 else (1.5 if min(h, w) < 220 else 1.0)
    work = cv2.resize(bgr, (int(round(w * scale_up)), int(round(h * scale_up))), interpolation=cv2.INTER_CUBIC) if scale_up > 1.01 else bgr.copy()

    # 1. Smooth background illumination division removes shadows & curled-edge darkening
    gray = cv2.cvtColor(work, cv2.COLOR_BGR2GRAY).astype(np.float32)
    sigma = max(11.0, float(min(work.shape[:2])) * 0.06)
    bg = cv2.GaussianBlur(gray, (0, 0), sigmaX=sigma, sigmaY=sigma)
    flat_l = np.clip((gray / np.maximum(bg, 16.0)) * 242.0, 0.0, 255.0)

    # 2. Boost blue/dark ballpoint ink relative to light neutral ruled lines
    b_ch = work[:, :, 0].astype(np.float32)
    r_ch = work[:, :, 2].astype(np.float32)
    blue_ink = np.clip(b_ch - r_ch - 6.0, 0.0, 60.0)
    ink_pop = np.clip(flat_l - blue_ink * 1.15, 0.0, 255.0).astype(np.uint8)

    # 3. Gentle CLAHE + mild unsharp mask
    clahe_l = cv2.createCLAHE(clipLimit=2.2, tileGridSize=(8, 8)).apply(ink_pop)
    blur_s = cv2.GaussianBlur(clahe_l, (0, 0), sigmaX=1.0)
    sharp = cv2.addWeighted(clahe_l, 1.35, blur_s, -0.35, 0.0)
    return cv2.cvtColor(sharp, cv2.COLOR_GRAY2BGR)


def _detect_small_skew_angle_deg(padded_bgr: np.ndarray) -> float:
    """Estimate small residual tilt (4..38 deg) from parallel dark text/ruled lines inside crop."""
    gray = cv2.cvtColor(padded_bgr, cv2.COLOR_BGR2GRAY).astype(np.float32)
    blur = cv2.GaussianBlur(gray, (0, 0), sigmaX=7.0, sigmaY=7.0)
    resp = np.clip(blur - gray, 0.0, 255.0)
    edges = np.where(resp > 9.0, np.uint8(255), np.uint8(0))
    min_len = max(28.0, float(min(padded_bgr.shape[:2])) * 0.25)
    segs = cv2.HoughLinesP(edges, 1.0, np.pi / 360.0, max(20, int(min_len * 0.65)), minLineLength=min_len, maxLineGap=10.0)
    if segs is None or len(segs) < 2:
        return 0.0
    angles: list[tuple[float, float]] = []
    for raw in segs[:, 0]:
        x1, y1, x2, y2 = (float(raw[0]), float(raw[1]), float(raw[2]), float(raw[3]))
        ln = float(np.hypot(x2 - x1, y2 - y1))
        ang = float((np.degrees(np.arctan2(y2 - y1, x2 - x1)) + 90.0) % 180.0 - 90.0)
        # Fold near-vertical rulings to [-45, 45] so cardinal OCR handles 90 deg while we fix residual tilt
        if abs(ang) > 45.0:
            ang = ((ang + 45.0) % 90.0) - 45.0
        angles.append((ang, ln))
    if not angles:
        return 0.0
    total_w = sum(w for _, w in angles)
    hist = np.zeros(91, dtype=np.float64)
    for a, w in angles:
        b = int(round(a)) + 45
        if 0 <= b < 91:
            hist[b] += w
    peak = int(np.argmax(hist))
    peak_ang = float(peak - 45)
    inliers = [(a, w) for a, w in angles if abs(a - peak_ang) <= 5.0]
    inlier_w = sum(w for _, w in inliers)
    if len(inliers) < 2 or inlier_w < max(min_len * 1.5, 0.45 * total_w):
        return 0.0
    mean_ang = sum(a * w for a, w in inliers) / max(inlier_w, 1e-6)
    return float(mean_ang) if 4.5 <= abs(mean_ang) <= 38.0 else 0.0


def _map_skew_box_back(poly: list[list[float]], inv_mat: np.ndarray, pad: int = 24) -> list[list[float]]:
    out: list[list[float]] = []
    for rx, ry in poly:
        ox = float(inv_mat[0, 0] * rx + inv_mat[0, 1] * ry + inv_mat[0, 2])
        oy = float(inv_mat[1, 0] * rx + inv_mat[1, 1] * ry + inv_mat[1, 2])
        out.append([round(max(0.0, ox - pad), 2), round(max(0.0, oy - pad), 2)])
    return out


def _recognize_best_cardinal_orientation(
    ocr_engine: PaddleOcrEngine,
    padded_bgr: np.ndarray,
) -> tuple[list[tuple[list[list[float]], str, float]], int]:
    """Run OCR at 0 deg and probe 90/180/270 deg when text may be vertical or upside-down."""
    ph, pw = padded_bgr.shape[:2]
    raw_0 = ocr_engine.recognize(padded_bgr)

    # Check if 0-deg pass already found clear wide horizontal printed lines with high confidence
    if len(raw_0) >= 3:
        horiz_confs = []
        for box, txt, conf in raw_0:
            xs = [pt[0] for pt in box]
            ys = [pt[1] for pt in box]
            bw, bh = max(xs) - min(xs), max(ys) - min(ys)
            if bw >= bh * 1.25 and any(ch.isalnum() for ch in txt):
                horiz_confs.append(float(conf))
        if len(horiz_confs) >= 2 and float(np.mean(horiz_confs)) >= 0.88:
            return raw_0, 0

    def _score_pass(items: list[tuple[list[list[float]], str, float]]) -> float:
        total = 0.0
        for box, txt, conf in items:
            alnum = sum(ch.isalnum() for ch in txt)
            if alnum == 0:
                continue
            xs = [pt[0] for pt in box]
            ys = [pt[1] for pt in box]
            bw, bh = max(xs) - min(xs), max(ys) - min(ys)
            # Upright text lines are wider than tall; RapidOCR's 0-deg pass wraps vertical text into tall boxes
            aspect_weight = 1.45 if bw >= bh * 1.1 else 0.35
            total += float(conf) * (float(alnum) ** 0.5) * aspect_weight
        return total

    best_rot = 0
    best_items = raw_0
    best_score = _score_pass(raw_0)

    rot_specs = [
        (90, cv2.ROTATE_90_CLOCKWISE),
        (180, cv2.ROTATE_180),
        (270, cv2.ROTATE_90_COUNTERCLOCKWISE),
    ]
    for rot_deg, flag in rot_specs:
        try:
            cand_items = ocr_engine.recognize(cv2.rotate(padded_bgr, flag))
        except Exception:
            continue
        sc = _score_pass(cand_items)
        if sc > best_score + 0.15:
            best_score = sc
            best_rot = rot_deg
            best_items = cand_items

    mapped_back = [
        (_map_rotated_box_back(box, best_rot, pw, ph, pad=24), txt, conf)
        for box, txt, conf in best_items
    ]

    # Targeted handwriting enhancement + deskew fallback when normal 4-way OCR finds < 2 boxes or low confidence
    normal_mean_conf = (
        float(np.mean([c for _, t, c in mapped_back if any(ch.isalnum() for ch in t)]))
        if any(any(ch.isalnum() for ch in t) for _, t, _ in mapped_back)
        else 0.0
    )
    needs_hw_fallback = (len(mapped_back) < 2 or normal_mean_conf < 0.65) and max(ph, pw) < 760
    if needs_hw_fallback:
        enhanced_bgr = _enhance_handwriting_for_ocr(padded_bgr)
        eh, ew = enhanced_bgr.shape[:2]
        scale_x = float(ew) / float(max(1, pw))
        scale_y = float(eh) / float(max(1, ph))

        best_up_rot = best_rot
        best_up_items: list[tuple[list[list[float]], str, float]] = []
        best_up_score = best_score
        for rot_deg, flag in [(0, None)] + rot_specs:
            test_img = enhanced_bgr if flag is None else cv2.rotate(enhanced_bgr, flag)
            try:
                cand_items = ocr_engine.recognize(test_img)
            except Exception:
                continue
            sc = _score_pass(cand_items)
            if sc > best_up_score + 0.15:
                best_up_score = sc
                best_up_rot = rot_deg
                best_up_items = cand_items

        if best_up_items:
            mapped_back = [
                (
                    _map_rotated_box_back(
                        [[pt[0] / scale_x, pt[1] / scale_y] for pt in box],
                        best_up_rot,
                        pw,
                        ph,
                        pad=24,
                    ),
                    txt,
                    conf,
                )
                for box, txt, conf in best_up_items
            ]
            best_rot = best_up_rot
            best_score = best_up_score

        # Residual deskew fallback for tilted ruled/handwritten scraps (4.5..38 deg)
        skew_deg = _detect_small_skew_angle_deg(padded_bgr)
        if abs(skew_deg) >= 4.5 and len(mapped_back) < 2:
            cx, cy = pw / 2.0, ph / 2.0
            mat = cv2.getRotationMatrix2D((cx, cy), skew_deg, 1.0)
            cos_a, sin_a = abs(mat[0, 0]), abs(mat[0, 1])
            nw = max(1, int(np.ceil(ph * sin_a + pw * cos_a)))
            nh = max(1, int(np.ceil(ph * cos_a + pw * sin_a)))
            mat[0, 2] += nw / 2.0 - cx
            mat[1, 2] += nh / 2.0 - cy
            inv_mat = cv2.invertAffineTransform(mat)
            deskewed = cv2.warpAffine(
                padded_bgr, mat, (nw, nh), flags=cv2.INTER_CUBIC, borderMode=cv2.BORDER_CONSTANT, value=(255, 255, 255)
            )
            deskew_enh = _enhance_handwriting_for_ocr(deskewed)
            dh, dw = deskew_enh.shape[:2]
            dsx = float(dw) / float(max(1, nw))
            dsy = float(dh) / float(max(1, nh))
            best_dk_rot = 0
            best_dk_items: list[tuple[list[list[float]], str, float]] = []
            best_dk_score = best_score
            for rot_deg, flag in [(0, None)] + rot_specs:
                test_img = deskew_enh if flag is None else cv2.rotate(deskew_enh, flag)
                try:
                    cand_items = ocr_engine.recognize(test_img)
                except Exception:
                    continue
                sc = _score_pass(cand_items)
                if sc > best_dk_score + 0.15:
                    best_dk_score = sc
                    best_dk_rot = rot_deg
                    best_dk_items = cand_items
            if best_dk_items:
                mapped_back = [
                    (
                        _map_skew_box_back(
                            _map_rotated_box_back(
                                [[pt[0] / dsx, pt[1] / dsy] for pt in box],
                                best_dk_rot,
                                nw,
                                nh,
                                pad=0,
                            ),
                            inv_mat,
                            pad=24,
                        ),
                        txt,
                        conf,
                    )
                    for box, txt, conf in best_dk_items
                ]
                best_rot = best_dk_rot

    return mapped_back, best_rot


def run_masked_fragment_ocr(
    rgb: np.ndarray,
    mask: np.ndarray,
    enabled: bool = True,
    script: str = "latin",
    engine: PaddleOcrEngine | None = None,
) -> OcrResult:
    """Extract text boxes from masked fragment pixels; never modifies source images."""
    h, w = rgb.shape[:2]
    if not enabled:
        return OcrResult(
            ocr_available=False,
            engine_backend="disabled",
            script=script,
            recognized_text="",
            mean_confidence=0.0,
            box_count=0,
            dominant_orientation_deg=0.0,
            boxes=[],
            status="disabled",
            limitations=OCR_LIMITATIONS_NOTE,
            failure_reason="OCR was disabled in feature extraction request.",
        )

    if min(h, w) < 36:
        return OcrResult(
            ocr_available=False,
            engine_backend="skipped",
            script=script,
            recognized_text="",
            mean_confidence=0.0,
            box_count=0,
            dominant_orientation_deg=0.0,
            boxes=[],
            status="skipped_low_resolution",
            limitations=OCR_LIMITATIONS_NOTE,
            failure_reason=f"Fragment dimensions ({w}x{h}) are below the minimum 36px threshold for reliable OCR.",
        )

    ocr_engine = engine or get_ocr_engine()
    if not ocr_engine.is_available:
        return OcrResult(
            ocr_available=False,
            engine_backend=ocr_engine.backend_name,
            script=script,
            recognized_text="",
            mean_confidence=0.0,
            box_count=0,
            dominant_orientation_deg=0.0,
            boxes=[],
            status="unavailable",
            limitations=OCR_LIMITATIONS_NOTE,
            failure_reason=ocr_engine.init_error or "OCR engine is not initialized.",
        )

    try:
        padded_bgr = prepare_masked_ocr_canvas(rgb, mask)
        mapped_boxes, best_rot_cw = _recognize_best_cardinal_orientation(ocr_engine, padded_bgr)
    except Exception as exc:
        return OcrResult(
            ocr_available=False,
            engine_backend=ocr_engine.backend_name,
            script=script,
            recognized_text="",
            mean_confidence=0.0,
            box_count=0,
            dominant_orientation_deg=0.0,
            boxes=[],
            status="failed",
            limitations=OCR_LIMITATIONS_NOTE,
            failure_reason=str(exc),
        )

    boxes: list[OcrTextBox] = []
    angles: list[float] = []
    confs: list[float] = []
    texts: list[str] = []

    for shifted_poly, txt, conf in mapped_boxes:
        cleaned_txt = txt.strip()
        if not cleaned_txt:
            continue
        center, angle, bucket = compute_box_orientation(shifted_poly)
        # When 90/180/270-deg rotation produced the readable boxes, ensure angle matches the true
        # reading direction (-90 for +90 CW needed to straighten, +90 for +270 CW needed to straighten)
        if best_rot_cw != 0:
            expected_base = 180.0 if best_rot_cw == 180 else float(-best_rot_cw if best_rot_cw == 90 else 90)
            diff = abs(((angle - expected_base + 180.0) % 360.0) - 180.0)
            if diff > 45.0:
                angle = expected_base
                bucket = int(round(angle / 90.0) * 90) % 360
        boxes.append(
            OcrTextBox(
                text=cleaned_txt,
                confidence=round(conf, 4),
                box_polygon=shifted_poly,
                center=center,
                angle_deg=angle,
                orientation_bucket=bucket,
            )
        )
        angles.append(angle)
        confs.append(conf)
        texts.append(cleaned_txt)

    if not boxes:
        return OcrResult(
            ocr_available=True,
            engine_backend=ocr_engine.backend_name,
            script=script,
            recognized_text="",
            mean_confidence=0.0,
            box_count=0,
            dominant_orientation_deg=0.0,
            boxes=[],
            status="no_text_detected",
            limitations=OCR_LIMITATIONS_NOTE,
            failure_reason="No legible printed text blocks detected inside masked region.",
        )

    return OcrResult(
        ocr_available=True,
        engine_backend=ocr_engine.backend_name,
        script=script,
        recognized_text="\n".join(texts),
        mean_confidence=round(float(np.mean(confs)), 4),
        box_count=len(boxes),
        dominant_orientation_deg=dominant_text_orientation(angles, confs),
        boxes=boxes,
        status="completed",
        limitations=OCR_LIMITATIONS_NOTE,
        failure_reason=None,
    )
