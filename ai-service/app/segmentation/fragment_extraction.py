"""Crop extraction, local quality estimation, and coordinate transform matrices."""

from __future__ import annotations

import cv2
import numpy as np

from app.segmentation.contour_detection import classify_edge_type, normalize_contour_polygon
from app.segmentation.mask_generation import encode_fragment_crop_and_mask
from app.segmentation.models import (
    BoundingBox,
    SegmentedFragmentData,
    SegmentedFragmentMetadata,
)


def _compute_local_quality(working_rgb: np.ndarray, mask: np.ndarray, bbox: BoundingBox) -> float:
    """Estimate fragment clarity (0..100) restricted strictly inside the fragment mask."""
    roi_rgb = working_rgb[bbox.y : bbox.y + bbox.height, bbox.x : bbox.x + bbox.width]
    roi_mask = mask[bbox.y : bbox.y + bbox.height, bbox.x : bbox.x + bbox.width] > 0
    if not np.any(roi_mask):
        return 0.0

    gray = cv2.cvtColor(roi_rgb, cv2.COLOR_RGB2GRAY)
    lap = cv2.Laplacian(gray, cv2.CV_64F)
    masked_lap = lap[roi_mask]
    sharpness = float(np.var(masked_lap)) if masked_lap.size else 0.0
    sharp_norm = min(1.0, sharpness / 160.0)

    masked_gray = gray[roi_mask]
    contrast_norm = min(1.0, float(np.std(masked_gray)) / 50.0)
    size_norm = min(1.0, min(bbox.width, bbox.height) / 180.0)

    score = (0.45 * sharp_norm + 0.30 * contrast_norm + 0.25 * size_norm) * 100.0
    return round(float(max(0.0, min(100.0, score))), 1)


def extract_fragment_data(
    index: int,
    working_rgb: np.ndarray,
    contour: np.ndarray,
    full_mask: np.ndarray,
    padding_px: int = 8,
    is_touching_split: bool = False,
    is_overlapping_suspect: bool = False,
) -> SegmentedFragmentData:
    """Crop mask/RGB cleanly and record exact bidirectional working<->fragment transforms."""
    img_h, img_w = working_rgb.shape[:2]
    rx, ry, rw, rh = cv2.boundingRect(contour)
    x0 = max(0, rx - padding_px)
    y0 = max(0, ry - padding_px)
    x1 = min(img_w, rx + rw + padding_px)
    y1 = min(img_h, ry + rh + padding_px)

    bbox = BoundingBox(x=x0, y=y0, width=max(1, x1 - x0), height=max(1, y1 - y0))
    source_poly = normalize_contour_polygon(contour)
    local_poly = [[round(px - x0, 2), round(py - y0, 2)] for px, py in source_poly]

    src_to_frag = [[1.0, 0.0, float(-x0)], [0.0, 1.0, float(-y0)], [0.0, 0.0, 1.0]]
    frag_to_src = [[1.0, 0.0, float(x0)], [0.0, 1.0, float(y0)], [0.0, 0.0, 1.0]]

    rect = cv2.minAreaRect(contour)
    angle = float(rect[2])
    if rect[1][0] < rect[1][1]:
        angle += 90.0
    # Normalize rotation hint to [-90, 90]
    while angle > 90.0:
        angle -= 180.0
    while angle <= -90.0:
        angle += 180.0

    crop_png, mask_png = encode_fragment_crop_and_mask(working_rgb, full_mask, bbox)

    meta = SegmentedFragmentMetadata(
        index=index,
        bounding_box=bbox,
        source_polygon=source_poly,
        local_polygon=local_poly,
        source_to_fragment_matrix=src_to_frag,
        fragment_to_source_matrix=frag_to_src,
        crop_width=bbox.width,
        crop_height=bbox.height,
        area_px=round(float(cv2.contourArea(contour)), 2),
        perimeter_px=round(float(cv2.arcLength(contour, True)), 2),
        edge_type=classify_edge_type(contour),  # type: ignore[arg-type]
        rotation_hint=round(angle, 2),
        quality_score=_compute_local_quality(working_rgb, full_mask, bbox),
        is_touching_split=is_touching_split,
        is_overlapping_suspect=is_overlapping_suspect,
    )
    return SegmentedFragmentData(
        metadata=meta,
        crop_rgba_png_bytes=crop_png,
        mask_png_bytes=mask_png,
    )
