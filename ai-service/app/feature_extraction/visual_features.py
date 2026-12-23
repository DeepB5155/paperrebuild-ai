"""Mask-isolated visual, keypoint, table-line, diagram, and content-type clues."""

from __future__ import annotations

import cv2
import numpy as np

from app.feature_extraction.models import LineAnchor, VisualFeatures
from app.feature_extraction.texture import extract_texture_and_gradients


def _detect_structural_lines(gray: np.ndarray, interior: np.ndarray) -> tuple[list[LineAnchor], int, int, float, float]:
    """Detect printed/table horizontal & vertical lines, stroke density, and dark ink ratio inside mask."""
    h, w = gray.shape[:2]
    masked_gray = np.where(interior, gray, 255).astype(np.uint8)

    # Adaptive dark-ink mask restricted strictly inside interior fragment mask.
    blk = max(15, (min(h, w) // 8) | 1)
    inv_thresh = cv2.adaptiveThreshold(
        masked_gray,
        255,
        cv2.ADAPTIVE_THRESH_GAUSSIAN_C,
        cv2.THRESH_BINARY_INV,
        blk,
        12,
    )
    inv_thresh = np.where(interior, inv_thresh, 0).astype(np.uint8)
    ink_ratio = float(np.count_nonzero(inv_thresh)) / max(float(np.count_nonzero(interior)), 1.0)

    anchors: list[LineAnchor] = []
    h_count = 0
    v_count = 0

    if min(h, w) >= 40:
        h_ksize = max(25, w // 6)
        v_ksize = max(25, h // 6)
        h_kernel = cv2.getStructuringElement(cv2.MORPH_RECT, (h_ksize, 1))
        v_kernel = cv2.getStructuringElement(cv2.MORPH_RECT, (1, v_ksize))

        h_lines_img = cv2.morphologyEx(inv_thresh, cv2.MORPH_OPEN, h_kernel)
        v_lines_img = cv2.morphologyEx(inv_thresh, cv2.MORPH_OPEN, v_kernel)

        for orient, binary in [("horizontal", h_lines_img), ("vertical", v_lines_img)]:
            cnts, _ = cv2.findContours(binary, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
            for c in cnts:
                x, y, bw, bh = cv2.boundingRect(c)
                length = float(bw if orient == "horizontal" else bh)
                if length < max(25.0, min(w, h) * 0.15):
                    continue
                if orient == "horizontal":
                    h_count += 1
                    anchors.append(LineAnchor(orientation="horizontal", x1=float(x), y1=float(y + bh * 0.5), x2=float(x + bw), y2=float(y + bh * 0.5), length_px=round(length, 1)))
                else:
                    v_count += 1
                    anchors.append(LineAnchor(orientation="vertical", x1=float(x + bw * 0.5), y1=float(y), x2=float(x + bw * 0.5), y2=float(y + bh), length_px=round(length, 1)))

        # Hough line fallback captures tilted/diagonal ruled or grid lines (not strictly 0/90 deg)
        if len(anchors) < 4:
            min_len = float(max(28, min(w, h) // 5))
            raw_lines = cv2.HoughLinesP(inv_thresh, 1.0, np.pi / 180.0, threshold=35, minLineLength=int(min_len), maxLineGap=10)
            if raw_lines is not None:
                for entry in raw_lines[:28]:
                    lx1, ly1, lx2, ly2 = [int(v) for v in entry[0]]
                    seg_len = float(np.hypot(lx2 - lx1, ly2 - ly1))
                    if seg_len < min_len:
                        continue
                    orient = "horizontal" if abs(lx2 - lx1) >= abs(ly2 - ly1) else "vertical"
                    # Skip duplicates that overlap heavily with an existing anchor
                    mx, my = 0.5 * (lx1 + lx2), 0.5 * (ly1 + ly2)
                    if any(abs(0.5 * (a.x1 + a.x2) - mx) < 12.0 and abs(0.5 * (a.y1 + a.y2) - my) < 12.0 for a in anchors):
                        continue
                    anchors.append(
                        LineAnchor(
                            orientation=orient,
                            x1=float(lx1),
                            y1=float(ly1),
                            x2=float(lx2),
                            y2=float(ly2),
                            length_px=round(seg_len, 1),
                        )
                    )

    # Diagram stroke density: medium/long Canny contours not explained solely by horizontal/vertical table bars
    edges = cv2.Canny(masked_gray, 60, 160)
    edges = np.where(interior, edges, 0).astype(np.uint8)
    stroke_density = float(np.count_nonzero(edges)) / max(float(np.count_nonzero(interior)), 1.0)
    return anchors[:32], h_count, v_count, stroke_density, ink_ratio


def extract_visual_features(rgb: np.ndarray, mask: np.ndarray) -> VisualFeatures:
    """Compute masked color, Lab, ORB keypoints, table lines, and content classification hints."""
    h, w = mask.shape[:2]
    interior = (cv2.erode(mask, np.ones((3, 3), np.uint8), iterations=1) > 0) if min(h, w) >= 20 else (mask > 0)
    if not np.any(interior):
        interior = mask > 0

    pixels_rgb = rgb[interior]
    lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB)
    pixels_lab = lab[interior]

    # 24-bin RGB histogram (8 bins per R, G, B normalized jointly)
    rgb_hist: list[float] = []
    for ch in range(3):
        vals = pixels_rgb[:, ch] if pixels_rgb.size else np.zeros(1, dtype=np.uint8)
        h_c, _ = np.histogram(vals, bins=8, range=(0, 256))
        norm = h_c.astype(np.float64) / max(float(h_c.sum()), 1.0)
        rgb_hist.extend(round(float(v), 5) for v in norm)

    lab_mean = [round(float(pixels_lab[:, c].mean()), 2) for c in range(3)] if pixels_lab.size else [0.0, 0.0, 0.0]
    lab_std = [round(float(pixels_lab[:, c].std()), 2) for c in range(3)] if pixels_lab.size else [0.0, 0.0, 0.0]

    # Top dominant quantized colors (median + dark ink + accent cluster proxy)
    dominant_colors: list[list[int]] = []
    if pixels_rgb.size:
        med = [int(round(float(np.median(pixels_rgb[:, c])))) for c in range(3)]
        dominant_colors.append(med)
        bright_p85 = [int(round(float(np.percentile(pixels_rgb[:, c], 85)))) for c in range(3)]
        dark_p15 = [int(round(float(np.percentile(pixels_rgb[:, c], 15)))) for c in range(3)]
        if dark_p15 != med:
            dominant_colors.append(dark_p15)
        if bright_p85 != med and bright_p85 != dark_p15:
            dominant_colors.append(bright_p85)

    tex = extract_texture_and_gradients(rgb, mask)

    # ORB keypoints restricted strictly inside interior mask
    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)
    orb = cv2.ORB_create(nfeatures=200)
    mask_u8 = (interior.astype(np.uint8) * 255)
    keypoints = orb.detect(gray, mask_u8) if min(h, w) >= 24 else []
    quad_counts = [0.0, 0.0, 0.0, 0.0]
    for kp in keypoints:
        qx = 1 if kp.pt[0] >= w * 0.5 else 0
        qy = 1 if kp.pt[1] >= h * 0.5 else 0
        quad_counts[qy * 2 + qx] += 1.0
    kp_total = float(max(len(keypoints), 1))
    kp_quads = [round(c / kp_total, 4) for c in quad_counts]

    anchors, h_count, v_count, stroke_density, ink_ratio = _detect_structural_lines(gray, interior)

    # Photographic region proxy: high chroma variance + wide midtone color spread without high ink binary peaks
    hsv = cv2.cvtColor(rgb, cv2.COLOR_RGB2HSV)
    sat_vals = hsv[:, :, 1][interior]
    sat_ratio = float(np.mean(sat_vals > 45)) if sat_vals.size else 0.0

    hints: list[str] = []
    if h_count >= 1 and v_count >= 1:
        hints.append("tabular")
    elif h_count + v_count >= 2:
        hints.append("ruled_or_table_edge")
    if stroke_density >= 0.04 and (h_count + v_count) <= 2 and sat_ratio < 0.20:
        hints.append("diagram_or_dense_strokes")
    if sat_ratio >= 0.25 and tex.texture_entropy >= 2.2:
        hints.append("photographic_or_illustration")
    if ink_ratio >= 0.03 and "photographic_or_illustration" not in hints:
        hints.append("text_or_handwriting_candidate")
    if not hints:
        hints.append("mostly_blank_paper")

    return VisualFeatures(
        rgb_histogram_24=rgb_hist,
        lab_mean=lab_mean,
        lab_std=lab_std,
        dominant_colors_rgb=dominant_colors,
        gradient_orientation_hist_8=tex.gradient_orientation_hist_8,
        texture_histogram_8=tex.texture_histogram_8,
        texture_contrast=tex.texture_contrast,
        texture_entropy=tex.texture_entropy,
        keypoint_count=len(keypoints),
        keypoint_spatial_quadrants=kp_quads,
        table_line_count=h_count + v_count,
        horizontal_line_count=h_count,
        vertical_line_count=v_count,
        diagram_stroke_density=round(stroke_density, 4),
        ink_coverage_ratio=round(ink_ratio, 4),
        photographic_region_ratio=round(sat_ratio, 4),
        line_continuity_anchors=anchors,
        content_type_hints=hints,
    )
