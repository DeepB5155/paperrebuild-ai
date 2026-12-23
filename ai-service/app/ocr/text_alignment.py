"""Text box orientation and baseline angle helpers."""

from __future__ import annotations

import numpy as np


def compute_box_orientation(box_polygon: list[list[float]]) -> tuple[list[float], float, int]:
    """Compute [cx, cy], baseline angle in degrees (-180..180], and nearest 90-deg bucket."""
    if len(box_polygon) < 2:
        return [0.0, 0.0], 0.0, 0

    pts = np.asarray(box_polygon, dtype=np.float64)
    center = [round(float(pts[:, 0].mean()), 2), round(float(pts[:, 1].mean()), 2)]
    p0 = pts[0]
    p1 = pts[1]
    angle = float(np.degrees(np.arctan2(p1[1] - p0[1], p1[0] - p0[0])))
    bucket = int((round(angle / 90.0) * 90) % 360)
    return center, round(angle, 2), bucket


def dominant_text_orientation(angles: list[float], confidences: list[float]) -> float:
    """Return confidence-weighted dominant text baseline orientation in degrees."""
    if not angles:
        return 0.0
    weights = np.maximum(np.asarray(confidences, dtype=np.float64), 0.05)
    rads = np.radians(np.asarray(angles, dtype=np.float64))
    mean_x = float(np.sum(weights * np.cos(rads)))
    mean_y = float(np.sum(weights * np.sin(rads)))
    return round(float(np.degrees(np.arctan2(mean_y, mean_x))), 2)
