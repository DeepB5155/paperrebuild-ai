"""Boundary edge segmentation, curvature/roughness profiles, and masked near-edge statistics."""

from __future__ import annotations

import cv2
import numpy as np

from app.feature_extraction.models import BoundaryEdgeSegment, EdgeFeatures


def _find_corner_indices_on_contour(contour_pts: np.ndarray, target_vertices: np.ndarray) -> list[int]:
    """Match simplified polygon vertices back onto ordered indices along the dense contour."""
    indices: list[int] = []
    for v in target_vertices:
        dists = np.linalg.norm(contour_pts - v, axis=1)
        idx = int(np.argmin(dists))
        if idx not in indices:
            indices.append(idx)
    indices.sort()
    return indices


def _compute_segment_shape_signature(seg_pts: np.ndarray, bins: int = 16) -> tuple[list[float], float, float]:
    """Project segment points onto start->end chord to yield a normalized shape profile + roughness."""
    start = seg_pts[0]
    end = seg_pts[-1]
    chord = end - start
    chord_len = max(float(np.linalg.norm(chord)), 1.0)
    unit_t = chord / chord_len
    unit_n = np.array([-unit_t[1], unit_t[0]], dtype=np.float64)

    rel = seg_pts - start
    along = (rel @ unit_t) / chord_len
    perp = (rel @ unit_n) / chord_len

    sample_positions = np.linspace(0.0, 1.0, bins)
    order = np.argsort(along)
    profile = np.interp(sample_positions, along[order], perp[order])

    roughness = float(np.std(perp) * chord_len)
    return [round(float(v), 5) for v in profile], roughness, chord_len


def _sample_near_edge_visual(
    rgb: np.ndarray,
    mask: np.ndarray,
    grad_mag: np.ndarray,
    seg_pts: np.ndarray,
) -> tuple[list[float], float]:
    """Sample color & gradient continuity strictly inside mask pixels adjacent to this boundary edge."""
    h, w = mask.shape[:2]
    edge_strip = np.zeros((h, w), dtype=np.uint8)
    poly = np.round(seg_pts).astype(np.int32).reshape(-1, 1, 2)
    cv2.polylines(edge_strip, [poly], isClosed=False, color=255, thickness=9)
    valid_strip = (edge_strip > 0) & (mask > 0)

    if not np.any(valid_strip):
        return [0.0, 0.0, 0.0], 0.0

    strip_rgb = rgb[valid_strip]
    mean_rgb = [round(float(strip_rgb[:, c].mean()), 2) for c in range(3)]
    grad_energy = round(float(np.mean(grad_mag[valid_strip])), 3)
    return mean_rgb, grad_energy


def extract_edge_features(
    rgb: np.ndarray,
    mask: np.ndarray,
    contour: np.ndarray,
) -> EdgeFeatures:
    """Decompose contour into boundary segments with geometry, classification, and masked edge cues."""
    pts = contour.reshape(-1, 2).astype(np.float64)
    n = len(pts)
    if n < 8:
        return EdgeFeatures(
            overall_edge_class="unknown",
            straight_edge_ratio=0.0,
            irregular_edge_ratio=0.0,
            dominant_sides_count=0,
            segments=[],
        )

    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)
    gx = cv2.Sobel(gray, cv2.CV_32F, 1, 0, ksize=3)
    gy = cv2.Sobel(gray, cv2.CV_32F, 0, 1, ksize=3)
    grad_mag = cv2.magnitude(gx, gy)

    peri = max(float(cv2.arcLength(contour, True)), 1.0)
    approx = cv2.approxPolyDP(contour, 0.02 * peri, True).reshape(-1, 2).astype(np.float64)
    corner_indices = _find_corner_indices_on_contour(pts, approx)

    # Cap segments at 12 and ensure at least 4 sides if polygon is dense.
    if len(corner_indices) < 3:
        corner_indices = [int(i * n / 4) for i in range(4)]
    elif len(corner_indices) > 12:
        step = len(corner_indices) / 12.0
        corner_indices = [corner_indices[int(i * step)] for i in range(12)]

    segments: list[BoundaryEdgeSegment] = []
    num_segs = len(corner_indices)

    for seg_idx in range(num_segs):
        i_start = corner_indices[seg_idx]
        i_end = corner_indices[(seg_idx + 1) % num_segs]
        if i_end > i_start:
            seg_pts = pts[i_start : i_end + 1]
        else:
            seg_pts = np.vstack([pts[i_start:], pts[: i_end + 1]])

        if len(seg_pts) < 2:
            continue

        signature, roughness, chord_len = _compute_segment_shape_signature(seg_pts)
        # Compute arc length along this segment
        diffs = np.diff(seg_pts, axis=0)
        seg_len = float(np.sum(np.linalg.norm(diffs, axis=1)))
        tangent = float(np.degrees(np.arctan2(seg_pts[-1][1] - seg_pts[0][1], seg_pts[-1][0] - seg_pts[0][0])))

        # Normalized curvature / deviation along segment
        rel_roughness = roughness / max(chord_len, 1.0)
        curvature_est = rel_roughness * 4.0

        if rel_roughness < 0.015:
            edge_cls = "straight"
            edge_conf = min(0.99, round(1.0 - rel_roughness * 20.0, 3))
        elif rel_roughness < 0.038:
            edge_cls = "mixed"
            edge_conf = round(max(0.5, 1.0 - abs(rel_roughness - 0.026) * 15.0), 3)
        else:
            edge_cls = "irregular"
            edge_conf = min(0.99, round(0.65 + min(0.34, rel_roughness * 3.0), 3))

        near_rgb, grad_energy = _sample_near_edge_visual(rgb, mask, grad_mag, seg_pts)

        segments.append(
            BoundaryEdgeSegment(
                segment_index=len(segments),
                start_point=[round(float(seg_pts[0][0]), 2), round(float(seg_pts[0][1]), 2)],
                end_point=[round(float(seg_pts[-1][0]), 2), round(float(seg_pts[-1][1]), 2)],
                length_px=round(seg_len, 2),
                tangent_deg=round(tangent, 2),
                curvature_mean=round(curvature_est, 5),
                curvature_std=round(rel_roughness, 5),
                roughness=round(roughness, 3),
                edge_class=edge_cls,  # type: ignore[arg-type]
                edge_confidence=max(0.1, edge_conf),
                shape_signature=signature,
                near_edge_mean_rgb=near_rgb,
                near_edge_gradient_energy=grad_energy,
            )
        )

    total_len = max(sum(s.length_px for s in segments), 1.0)
    straight_ratio = round(sum(s.length_px for s in segments if s.edge_class == "straight") / total_len, 4)
    irregular_ratio = round(sum(s.length_px for s in segments if s.edge_class == "irregular") / total_len, 4)

    if straight_ratio >= 0.72:
        overall = "straight"
    elif irregular_ratio >= 0.65:
        overall = "irregular"
    elif segments:
        overall = "mixed"
    else:
        overall = "unknown"

    return EdgeFeatures(
        overall_edge_class=overall,  # type: ignore[arg-type]
        straight_edge_ratio=straight_ratio,
        irregular_edge_ratio=irregular_ratio,
        dominant_sides_count=len(segments),
        segments=segments,
    )
