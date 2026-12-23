"""Mask-isolated geometric feature extraction for Phase 8."""

from __future__ import annotations

import cv2
import numpy as np

from app.feature_extraction.models import GeometryFeatures


def _discrete_contour_curvatures(contour_pts: np.ndarray) -> np.ndarray:
    """Compute turning-angle curvature along a closed polyline sampled by step k."""
    n = len(contour_pts)
    if n < 6:
        return np.zeros(0, dtype=np.float64)
    k = max(2, min(8, n // 12))
    curvatures: list[float] = []
    for i in range(n):
        p_prev = contour_pts[(i - k) % n]
        p_curr = contour_pts[i]
        p_next = contour_pts[(i + k) % n]
        v1 = p_curr - p_prev
        v2 = p_next - p_curr
        n1 = float(np.linalg.norm(v1))
        n2 = float(np.linalg.norm(v2))
        if n1 < 1e-4 or n2 < 1e-4:
            curvatures.append(0.0)
            continue
        cos_theta = float(np.clip(np.dot(v1, v2) / (n1 * n2), -1.0, 1.0))
        angle = float(np.arccos(cos_theta))
        curvatures.append(angle / max(0.5 * (n1 + n2), 1.0))
    return np.array(curvatures, dtype=np.float64)


def extract_primary_contour(mask: np.ndarray) -> np.ndarray:
    """Extract the largest external contour strictly from the binary fragment mask."""
    contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_NONE)
    if not contours:
        h, w = mask.shape[:2]
        return np.array([[[0, 0]], [[w - 1, 0]], [[w - 1, h - 1]], [[0, h - 1]]], dtype=np.int32)
    return max(contours, key=cv2.contourArea)


def extract_geometry_features(mask: np.ndarray) -> tuple[GeometryFeatures, np.ndarray]:
    """Compute fragment geometry, hull, centroid, curvature, and corner candidates."""
    h, w = mask.shape[:2]
    contour = extract_primary_contour(mask)
    area = float(cv2.contourArea(contour))
    perimeter = float(cv2.arcLength(contour, True))

    moments = cv2.moments(mask, binaryImage=True)
    if moments["m00"] > 1e-6:
        cx = float(moments["m10"] / moments["m00"])
        cy = float(moments["m01"] / moments["m00"])
    else:
        cx, cy = w * 0.5, h * 0.5

    rx, ry, rw, rh = cv2.boundingRect(contour)
    hull = cv2.convexHull(contour)
    hull_area = max(float(cv2.contourArea(hull)), 1.0)
    solidity = float(np.clip(area / hull_area, 0.0, 1.0))

    rect = cv2.minAreaRect(contour)
    angle = float(rect[2])
    if rect[1][0] < rect[1][1]:
        angle += 90.0
    while angle > 90.0:
        angle -= 180.0
    while angle <= -90.0:
        angle += 180.0

    # Corner candidates via polygonal Douglas-Peucker on contour
    approx_corners = cv2.approxPolyDP(contour, 0.018 * max(perimeter, 1.0), True).reshape(-1, 2)
    corners_list = [[round(float(x), 2), round(float(y), 2)] for x, y in approx_corners[:24]]

    pts = contour.reshape(-1, 2).astype(np.float64)
    if len(pts) > 256:
        step = max(1, len(pts) // 256)
        sampled_pts = pts[::step]
    else:
        sampled_pts = pts
    curvs = _discrete_contour_curvatures(sampled_pts)

    straight_approx = cv2.approxPolyDP(contour, 0.012 * max(perimeter, 1.0), True)
    aspect_ratio = round(float(max(rw, 1) / max(rh, 1)), 4)

    geo = GeometryFeatures(
        area_px=round(area, 2),
        perimeter_px=round(perimeter, 2),
        width=int(w),
        height=int(h),
        aspect_ratio=aspect_ratio,
        centroid=[round(cx, 2), round(cy, 2)],
        bounding_box=[int(rx), int(ry), int(rw), int(rh)],
        convex_hull_area=round(hull_area, 2),
        solidity=round(solidity, 4),
        principal_orientation_deg=round(angle, 2),
        corner_count=len(corners_list),
        corners=corners_list,
        contour_points_count=int(len(pts)),
        curvature_mean=round(float(np.mean(curvs)) if curvs.size else 0.0, 5),
        curvature_std=round(float(np.std(curvs)) if curvs.size else 0.0, 5),
        approx_straight_segments_count=int(len(straight_approx)),
    )
    return geo, contour
