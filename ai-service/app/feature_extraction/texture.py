"""Mask-isolated gradient orientation and surface texture descriptors."""

from __future__ import annotations

from dataclasses import dataclass

import cv2
import numpy as np


@dataclass(frozen=True)
class TextureStats:
    """Gradient histogram and surface texture descriptors strictly inside fragment mask."""

    gradient_orientation_hist_8: list[float]
    texture_histogram_8: list[float]
    texture_contrast: float
    texture_entropy: float


def _erode_interior_mask(mask: np.ndarray) -> np.ndarray:
    """Erode slightly to avoid background edge artifacts while preserving small masks."""
    h, w = mask.shape[:2]
    if min(h, w) < 20 or int(np.count_nonzero(mask)) < 200:
        return mask > 0
    eroded = cv2.erode(mask, np.ones((3, 3), dtype=np.uint8), iterations=1)
    return (eroded > 0) if np.any(eroded > 0) else (mask > 0)


def extract_texture_and_gradients(rgb: np.ndarray, mask: np.ndarray) -> TextureStats:
    """Extract 8-bin Sobel gradient orientation histogram and local texture variation inside mask."""
    interior = _erode_interior_mask(mask)
    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)

    # 1. Sobel gradient magnitude + unsigned orientation [0..180)
    gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
    mag, angle = cv2.cartToPolar(gx, gy, angleInDegrees=True)
    orientation = np.mod(angle, 180.0)

    valid_mag = mag[interior]
    valid_ori = orientation[interior]
    if valid_mag.size > 0 and float(valid_mag.sum()) > 1e-5:
        hist_g, _ = np.histogram(valid_ori, bins=8, range=(0.0, 180.0), weights=valid_mag)
        hist_g = hist_g / max(float(hist_g.sum()), 1e-6)
    else:
        hist_g = np.zeros(8, dtype=np.float64)

    # 2. Local contrast-based 8-bin texture histogram (deviation from local 5x5 mean)
    local_mean = cv2.boxFilter(gray.astype(np.float32), ddepth=-1, ksize=(5, 5))
    local_diff = np.abs(gray.astype(np.float32) - local_mean)
    masked_diff = local_diff[interior]

    if masked_diff.size > 0:
        hist_t, _ = np.histogram(np.clip(masked_diff, 0.0, 64.0), bins=8, range=(0.0, 64.0))
        probs = hist_t.astype(np.float64) / max(float(hist_t.sum()), 1.0)
        nonzero = probs[probs > 0]
        entropy = float(-np.sum(nonzero * np.log2(nonzero))) if nonzero.size else 0.0
        contrast = float(np.std(gray[interior]))
    else:
        probs = np.zeros(8, dtype=np.float64)
        entropy = 0.0
        contrast = 0.0

    return TextureStats(
        gradient_orientation_hist_8=[round(float(v), 5) for v in hist_g],
        texture_histogram_8=[round(float(v), 5) for v in probs],
        texture_contrast=round(contrast, 3),
        texture_entropy=round(entropy, 4),
    )
