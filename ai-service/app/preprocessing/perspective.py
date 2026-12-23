"""Safe perspective estimation, optional derived-working-copy warping, and coordinate mapping."""

from __future__ import annotations

from dataclasses import dataclass

import cv2
import numpy as np


@dataclass(frozen=True)
class PerspectiveResult:
    """Perspective diagnostics and projective transform relative to the EXIF-oriented frame."""

    skew_deg: float
    distortion_score: float
    corrected: bool
    working_rgb: np.ndarray
    oriented_to_working_matrix: np.ndarray


def apply_homography_point(matrix: list[list[float]] | np.ndarray, x: float, y: float) -> tuple[float, float]:
    """Map a 2D point through a 3x3 projective homography matrix."""
    h = np.asarray(matrix, dtype=np.float64)
    vec = h @ np.array([x, y, 1.0], dtype=np.float64)
    w = vec[2] if abs(vec[2]) > 1e-12 else 1e-12
    return float(vec[0] / w), float(vec[1] / w)


def _order_quad_points(pts: np.ndarray) -> np.ndarray:
    """Order 4 corner points as top-left, top-right, bottom-right, bottom-left."""
    rect = np.zeros((4, 2), dtype=np.float32)
    s = pts.sum(axis=1)
    diff = np.diff(pts, axis=1).ravel()
    rect[0] = pts[np.argmin(s)]
    rect[2] = pts[np.argmax(s)]
    rect[1] = pts[np.argmin(diff)]
    rect[3] = pts[np.argmax(diff)]
    return rect


def _edge_skew_degrees(p1: np.ndarray, p2: np.ndarray) -> float:
    """Return absolute angle offset (0..45 deg) of segment p1->p2 relative to nearest axis."""
    dx = float(p2[0] - p1[0])
    dy = float(p2[1] - p1[1])
    angle = abs(np.degrees(np.arctan2(dy, dx))) % 90.0
    return float(min(angle, 90.0 - angle))


def estimate_perspective(
    oriented_rgb: np.ndarray,
    apply_correction: bool = True,
    min_skew_deg: float = 2.5,
) -> PerspectiveResult:
    """Estimate perspective distortion and optionally rectify large, clear document quads."""
    h, w = oriented_rgb.shape[:2]
    identity = np.eye(3, dtype=np.float64)
    if h < 48 or w < 48:
        return PerspectiveResult(
            skew_deg=0.0,
            distortion_score=1.0,
            corrected=False,
            working_rgb=oriented_rgb,
            oriented_to_working_matrix=identity,
        )

    gray = cv2.cvtColor(oriented_rgb, cv2.COLOR_RGB2GRAY)
    blurred = cv2.GaussianBlur(gray, (5, 5), 0)
    edges = cv2.Canny(blurred, 50, 150)
    kernel = cv2.getStructuringElement(cv2.MORPH_RECT, (5, 5))
    closed = cv2.morphologyEx(edges, cv2.MORPH_CLOSE, kernel)

    contours, _ = cv2.findContours(closed, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    image_area = float(w * h)
    best_quad: np.ndarray | None = None
    best_area = 0.0

    for cnt in contours:
        area = cv2.contourArea(cnt)
        if area < image_area * 0.20 or area > image_area * 0.98:
            continue
        peri = cv2.arcLength(cnt, True)
        approx = cv2.approxPolyDP(cnt, 0.02 * peri, True)
        if len(approx) == 4 and cv2.isContourConvex(approx) and area > best_area:
            best_quad = approx.reshape(4, 2).astype(np.float32)
            best_area = area

    if best_quad is None:
        return PerspectiveResult(
            skew_deg=0.0,
            distortion_score=1.0,
            corrected=False,
            working_rgb=oriented_rgb,
            oriented_to_working_matrix=identity,
        )

    ordered = _order_quad_points(best_quad)
    tl, tr, br, bl = ordered
    top_skew = _edge_skew_degrees(tl, tr)
    bottom_skew = _edge_skew_degrees(bl, br)
    left_skew = _edge_skew_degrees(tl, bl)
    right_skew = _edge_skew_degrees(tr, br)

    top_w = float(np.linalg.norm(tr - tl))
    bottom_w = float(np.linalg.norm(br - bl))
    left_h = float(np.linalg.norm(bl - tl))
    right_h = float(np.linalg.norm(br - tr))

    keystone_w = abs(top_w - bottom_w) / max(top_w, bottom_w, 1.0)
    keystone_h = abs(left_h - right_h) / max(left_h, right_h, 1.0)
    skew_deg = float(max(top_skew, bottom_skew, left_skew, right_skew))
    effective_skew = float(max(skew_deg, max(keystone_w, keystone_h) * 35.0))
    distortion_score = float(max(0.0, min(1.0, 1.0 - (effective_skew / 25.0))))

    if not apply_correction or effective_skew < min_skew_deg:
        return PerspectiveResult(
            skew_deg=round(effective_skew, 3),
            distortion_score=round(distortion_score, 4),
            corrected=False,
            working_rgb=oriented_rgb,
            oriented_to_working_matrix=identity,
        )

    target_w = max(32, int(round(max(top_w, bottom_w))))
    target_h = max(32, int(round(max(left_h, right_h))))
    dst = np.array(
        [[0.0, 0.0], [target_w - 1.0, 0.0], [target_w - 1.0, target_h - 1.0], [0.0, target_h - 1.0]],
        dtype=np.float32,
    )
    homography = cv2.getPerspectiveTransform(ordered, dst)
    warped = cv2.warpPerspective(
        oriented_rgb,
        homography,
        (target_w, target_h),
        flags=cv2.INTER_CUBIC,
        borderMode=cv2.BORDER_REPLICATE,
    )
    return PerspectiveResult(
        skew_deg=round(effective_skew, 3),
        distortion_score=round(distortion_score, 4),
        corrected=True,
        working_rgb=warped,
        oriented_to_working_matrix=homography.astype(np.float64),
    )
