"""Contour extraction, touching-piece splitting, and edge-type classification."""

from __future__ import annotations

from dataclasses import dataclass

import cv2
import numpy as np


@dataclass(frozen=True)
class CandidateComponent:
    """Single connected fragment mask + contour before raster crop extraction."""

    contour: np.ndarray
    mask: np.ndarray
    is_touching_split: bool
    is_overlapping_suspect: bool


def _has_clear_saddle_valley(dist_map: np.ndarray, p1: tuple[int, int], p2: tuple[int, int]) -> bool:
    """Return True only when every internal path between peaks crosses a deep bottleneck (< 52% peak thickness)."""
    num_samples = max(12, int(np.hypot(p2[0] - p1[0], p2[1] - p1[1])))
    xs = np.linspace(p1[0], p2[0], num_samples).astype(int)
    ys = np.linspace(p1[1], p2[1], num_samples).astype(int)
    vals = dist_map[ys, xs]
    min_peak = float(min(dist_map[p1[1], p1[0]], dist_map[p2[1], p2[0]]))
    if min_peak < 18.0 or float(np.min(vals)) >= 0.52 * min_peak:
        return False

    # A concave single fragment can have a notched straight chord even when a thick body links both peaks.
    # Verify via binary search on connected components that no path inside >= 52% thickness connects them.
    cutoff = 0.52 * min_peak
    _, labels = cv2.connectedComponents((dist_map >= cutoff).astype(np.uint8))
    l1 = int(labels[p1[1], p1[0]])
    l2 = int(labels[p2[1], p2[0]])
    return not (l1 > 0 and l1 == l2)


def _find_distance_peaks(dist_map: np.ndarray, min_distance: int) -> list[tuple[int, int]]:
    """Locate well-separated local maxima in the distance transform."""
    max_val = float(dist_map.max())
    if max_val <= 4.0:
        return []

    dilated = cv2.dilate(dist_map, np.ones((min_distance * 2 + 1, min_distance * 2 + 1), np.uint8))
    local_max = (dist_map == dilated) & (dist_map >= 0.42 * max_val)
    ys, xs = np.where(local_max)

    # Sort descending by peak height and greedy-suppress within min_distance.
    candidates = sorted(
        [(float(dist_map[y, x]), int(x), int(y)) for y, x in zip(ys, xs)],
        reverse=True,
    )
    accepted: list[tuple[int, int]] = []
    for _, x, y in candidates:
        if all(np.hypot(x - ax, y - ay) >= min_distance for ax, ay in accepted):
            accepted.append((x, y))
        if len(accepted) >= 12:
            break
    return accepted


def split_touching_component(
    component_mask: np.ndarray,
    minimum_fragment_area: int,
) -> list[CandidateComponent]:
    """Attempt watershed split only when strong distance-valley neck evidence exists."""
    ys, xs = np.where(component_mask > 0)
    if ys.size == 0:
        return []

    x0, y0 = max(0, int(xs.min()) - 2), max(0, int(ys.min()) - 2)
    x1, y1 = min(component_mask.shape[1], int(xs.max()) + 3), min(component_mask.shape[0], int(ys.max()) + 3)
    sub_mask = component_mask[y0:y1, x0:x1]

    dist = cv2.distanceTransform(sub_mask, cv2.DIST_L2, 5)
    min_peak_dist = max(16, int(min(sub_mask.shape[:2]) * 0.18))
    raw_peaks = _find_distance_peaks(dist, min_peak_dist)

    # Collapse plateau peaks belonging to the same fragment (no deep valley between them).
    peaks: list[tuple[int, int]] = []
    for cand in raw_peaks:
        if all(_has_clear_saddle_valley(dist, cand, kept) for kept in peaks):
            peaks.append(cand)

    if len(peaks) < 2:
        contours, _ = cv2.findContours(component_mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
        if not contours:
            return []
        cnt = max(contours, key=cv2.contourArea)
        hull = cv2.convexHull(cnt)
        solidity = float(cv2.contourArea(cnt)) / max(float(cv2.contourArea(hull)), 1.0)
        return [
            CandidateComponent(
                contour=cnt,
                mask=component_mask,
                is_touching_split=False,
                is_overlapping_suspect=solidity < 0.78,
            )
        ]

    # Run watershed strictly across foreground peak seeds so background never erodes concave rims.
    markers = np.zeros(sub_mask.shape, dtype=np.int32)
    for idx, (px, py) in enumerate(peaks, start=2):
        cv2.circle(markers, (px, py), max(3, min_peak_dist // 4), idx, thickness=-1)

    dist_u8 = np.clip((dist / max(float(dist.max()), 1e-6)) * 255.0, 0, 255).astype(np.uint8)
    dist_bgr = cv2.cvtColor(255 - dist_u8, cv2.COLOR_GRAY2BGR)
    cv2.watershed(dist_bgr, markers)

    parent_area = max(1, int(np.count_nonzero(sub_mask)))
    split_results: list[CandidateComponent] = []
    children_area = 0
    for label_id in range(2, 2 + len(peaks)):
        part_sub = np.where((markers == label_id) & (sub_mask > 0), np.uint8(255), np.uint8(0))
        part_px = int(np.count_nonzero(part_sub))
        if part_px < minimum_fragment_area or float(part_px) / float(parent_area) < 0.14:
            continue
        full_part = np.zeros_like(component_mask)
        full_part[y0:y1, x0:x1] = part_sub
        contours, _ = cv2.findContours(full_part, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
        if not contours:
            continue
        largest = max(contours, key=cv2.contourArea)
        area = float(cv2.contourArea(largest))
        _, _, bw, bh = cv2.boundingRect(largest)
        extent = area / max(1.0, float(bw * bh))
        if area < minimum_fragment_area or extent < 0.25:
            continue
        children_area += int(area)
        split_results.append(
            CandidateComponent(
                contour=largest,
                mask=full_part,
                is_touching_split=True,
                is_overlapping_suspect=True,
            )
        )

    if len(split_results) >= 2 and float(children_area) / float(parent_area) >= 0.80:
        return split_results

    contours, _ = cv2.findContours(component_mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        return []
    return [
        CandidateComponent(
            contour=max(contours, key=cv2.contourArea),
            mask=component_mask,
            is_touching_split=False,
            is_overlapping_suspect=False,
        )
    ]


def extract_candidate_components(
    foreground_mask: np.ndarray,
    minimum_fragment_area: int,
    allow_touching_split: bool,
) -> list[CandidateComponent]:
    """Find external fragment contours, filter speckles, and split touching pairs if evidenced."""
    contours, _ = cv2.findContours(foreground_mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    components: list[CandidateComponent] = []

    for cnt in contours:
        area = float(cv2.contourArea(cnt))
        if area < minimum_fragment_area:
            continue

        comp_mask = np.zeros_like(foreground_mask)
        cv2.drawContours(comp_mask, [cnt], -1, 255, thickness=cv2.FILLED)

        hull = cv2.convexHull(cnt)
        hull_area = max(float(cv2.contourArea(hull)), 1.0)
        solidity = area / hull_area

        if allow_touching_split and solidity < 0.96:
            components.extend(split_touching_component(comp_mask, minimum_fragment_area))
        else:
            components.append(
                CandidateComponent(
                    contour=cnt,
                    mask=comp_mask,
                    is_touching_split=False,
                    is_overlapping_suspect=solidity < 0.78,
                )
            )

    # Sort deterministically top-to-bottom then left-to-right for stable fragment numbering.
    def sort_key(item: CandidateComponent) -> tuple[int, int]:
        x, y, _, _ = cv2.boundingRect(item.contour)
        return (y // 40, x)

    components.sort(key=sort_key)
    return components


def classify_edge_type(contour: np.ndarray) -> str:
    """Classify fragment contour into straight, irregular, or mixed cut type."""
    peri = max(float(cv2.arcLength(contour, True)), 1.0)
    area = float(cv2.contourArea(contour))
    hull = cv2.convexHull(contour)
    hull_area = max(float(cv2.contourArea(hull)), 1.0)
    solidity = area / hull_area

    coarse = cv2.approxPolyDP(contour, 0.02 * peri, True)
    fine = cv2.approxPolyDP(contour, 0.004 * peri, True)
    vertex_ratio = len(fine) / max(len(coarse), 1)

    # Compute mean point-to-coarse-polygon deviation along the detailed contour.
    coarse_poly = coarse.reshape(-1, 2).astype(np.float32)
    distances = [
        abs(float(cv2.pointPolygonTest(coarse_poly, (float(pt[0][0]), float(pt[0][1])), True)))
        for pt in fine
    ]
    mean_dev = float(np.mean(distances)) if distances else 0.0

    if len(coarse) <= 5 and solidity >= 0.94 and mean_dev < 1.8 and vertex_ratio <= 2.4:
        return "straight"
    if solidity >= 0.86 and mean_dev < 3.5 and len(coarse) <= 8:
        return "mixed"
    return "irregular"


def normalize_contour_polygon(contour: np.ndarray, max_points: int = 128) -> list[list[float]]:
    """Simplify contour slightly to compact polygon vertices [[x, y], ...]."""
    peri = max(float(cv2.arcLength(contour, True)), 1.0)
    eps = 0.0025 * peri
    approx = cv2.approxPolyDP(contour, eps, True).reshape(-1, 2)
    while len(approx) > max_points and eps < 0.05 * peri:
        eps *= 1.4
        approx = cv2.approxPolyDP(contour, eps, True).reshape(-1, 2)
    return [[round(float(x), 2), round(float(y), 2)] for x, y in approx]
