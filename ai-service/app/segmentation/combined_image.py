"""Foreground-background mask estimation for combined and individual fragment photos."""

from __future__ import annotations

import cv2
import numpy as np


def estimate_foreground_mask(
    working_rgb: np.ndarray,
    upload_type: str = "individual",
) -> tuple[np.ndarray, str]:
    """Build a cleaned binary uint8 foreground mask (255=paper, 0=background) plus backdrop label."""
    h, w = working_rgb.shape[:2]
    lab = cv2.cvtColor(working_rgb, cv2.COLOR_RGB2LAB).astype(np.float32)
    l_chan = lab[:, :, 0]
    a_chan = lab[:, :, 1]
    b_chan = lab[:, :, 2]

    border = max(3, min(h, w) // 25)
    border_mask = np.zeros((h, w), dtype=bool)
    border_mask[:border, :] = True
    border_mask[-border:, :] = True
    border_mask[:, :border] = True
    border_mask[:, -border:] = True

    bg_l = float(np.median(l_chan[border_mask]))
    bg_a = float(np.median(a_chan[border_mask]))
    bg_b = float(np.median(b_chan[border_mask]))
    bg_std_l = float(np.std(l_chan[border_mask]))
    bg_std_c = float(np.std(a_chan[border_mask]) + np.std(b_chan[border_mask]))

    # Edge fallback for pre-cropped individual scans that fill virtually the entire image without a backdrop.
    if upload_type == "individual" and bg_l > 185.0 and bg_std_l < 18.0 and float(np.mean(l_chan)) > 175.0:
        full_mask = np.full((h, w), 255, dtype=np.uint8)
        return full_mask, "full_frame_paper"

    chroma_dist = np.sqrt((a_chan - bg_a) ** 2 + (b_chan - bg_b) ** 2)
    delta_l = np.abs(l_chan - bg_l)

    if bg_l < 155.0:
        background_label = "textured_dark_or_medium" if bg_std_l > 10.0 or bg_std_c > 8.0 else "dark_matte"
        # Suppress shadows (pixels darker than background) while lifting bright paper + color differences.
        signed_l = np.maximum(l_chan - bg_l, 0.0)
        score = np.maximum(signed_l * 1.15, chroma_dist * 1.35)
    else:
        background_label = "textured_light" if bg_std_l > 12.0 else "light_backdrop"
        score = np.sqrt((delta_l * 1.0) ** 2 + (chroma_dist * 1.2) ** 2)

    score_u8 = np.clip(score, 0, 255).astype(np.uint8)
    blurred_score = cv2.GaussianBlur(score_u8, (5, 5), 0)
    otsu_val, otsu_mask = cv2.threshold(blurred_score, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)

    # Guard against low-contrast noise floor amplifying background texture (e.g. wood grain)
    min_floor = int(max(18, min(65, round(1.8 * bg_std_l + 1.2 * bg_std_c + 12))))
    if otsu_val < min_floor:
        _, otsu_mask = cv2.threshold(blurred_score, min_floor, 255, cv2.THRESH_BINARY)

    # Combine with mild adaptive threshold so cast shadows across bright paper don't drop dim corners.
    k_close = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7))
    k_open = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5))
    cleaned = cv2.morphologyEx(otsu_mask, cv2.MORPH_CLOSE, k_close, iterations=2)
    cleaned = cv2.morphologyEx(cleaned, cv2.MORPH_OPEN, k_open, iterations=1)

    # Fill interior holes caused by dark ink lines, stamps, or tables inside fragments.
    filled = fill_mask_holes(cleaned)
    return filled, background_label


def fill_mask_holes(binary_mask: np.ndarray) -> np.ndarray:
    """Fill dark ink/text holes completely enclosed within paper foreground components."""
    contours, hierarchy = cv2.findContours(binary_mask, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_SIMPLE)
    if hierarchy is None or len(contours) == 0:
        return binary_mask

    result = binary_mask.copy()
    for idx, h_info in enumerate(hierarchy[0]):
        # Parent >= 0 means inner hole contour
        if h_info[3] >= 0:
            cv2.drawContours(result, contours, idx, 255, thickness=cv2.FILLED)
    return result
