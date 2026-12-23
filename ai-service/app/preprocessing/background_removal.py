"""Non-destructive paper vs background separation estimation."""

from __future__ import annotations

from dataclasses import dataclass

import cv2
import numpy as np


@dataclass(frozen=True)
class BackgroundEstimate:
    """Diagnostics describing separation between paper foreground and background."""

    background_uniformity: float
    estimated_foreground_ratio: float
    paper_background_contrast: float


def estimate_paper_background(rgb: np.ndarray) -> BackgroundEstimate:
    """Estimate background uniformity and paper-to-background contrast without modifying input."""
    lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB)
    l_channel = lab[:, :, 0].astype(np.float32)

    h, w = l_channel.shape[:2]
    border = max(2, min(h, w) // 16)
    border_mask = np.zeros((h, w), dtype=bool)
    border_mask[:border, :] = True
    border_mask[-border:, :] = True
    border_mask[:, :border] = True
    border_mask[:, -border:] = True

    border_l = l_channel[border_mask]
    border_std = float(np.std(border_l)) if border_l.size else 0.0
    uniformity = max(0.0, min(1.0, 1.0 - (border_std / 50.0)))

    # Otsu thresholding on luminance provides a baseline paper/backdrop separation signal.
    l_u8 = l_channel.astype(np.uint8)
    _, otsu_mask = cv2.threshold(l_u8, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
    border_mean = float(np.mean(border_l)) if border_l.size else float(np.mean(l_channel))
    interior_l = l_channel[~border_mask] if np.any(~border_mask) else l_channel
    interior_mean = float(np.mean(interior_l))

    # Bright paper on dark backdrop vs dark paper on light backdrop:
    fg_mask = otsu_mask > 0 if interior_mean >= border_mean else otsu_mask == 0
    fg_ratio = float(np.mean(fg_mask))

    if np.any(fg_mask) and np.any(~fg_mask):
        fg_mean = float(np.mean(l_channel[fg_mask]))
        bg_mean = float(np.mean(l_channel[~fg_mask]))
        contrast = abs(fg_mean - bg_mean)
    else:
        contrast = 0.0

    return BackgroundEstimate(
        background_uniformity=round(uniformity, 4),
        estimated_foreground_ratio=round(fg_ratio, 4),
        paper_background_contrast=round(contrast, 2),
    )
