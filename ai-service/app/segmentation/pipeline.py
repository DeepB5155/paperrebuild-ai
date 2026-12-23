"""End-to-end Phase 7 segmentation orchestrator for detect, manual edit, split, and merge."""

from __future__ import annotations

import time

import cv2
import numpy as np

from app.preprocessing.image_loader import decode_and_normalize_image
from app.segmentation.combined_image import estimate_foreground_mask
from app.segmentation.contour_detection import extract_candidate_components
from app.segmentation.fragment_extraction import extract_fragment_data
from app.segmentation.mask_generation import render_segmentation_overlay
from app.segmentation.models import (
    SEGMENTATION_VERSION,
    SegmentationConfig,
    SegmentationOutput,
    SegmentedFragmentData,
)


def _decode_rgb(raw_bytes: bytes) -> np.ndarray:
    loaded = decode_and_normalize_image(raw_bytes, apply_exif_orientation=True, normalize_color_space=True)
    return loaded.oriented_rgb


def _rasterize_polygon_mask(width: int, height: int, polygon: list[list[float]]) -> tuple[np.ndarray, np.ndarray]:
    if len(polygon) < 3:
        raise ValueError("Boundary polygon must contain at least 3 points.")
    mask = np.zeros((height, width), dtype=np.uint8)
    pts = np.round(np.array(polygon, dtype=np.float64)).astype(np.int32).reshape(-1, 1, 2)
    pts[:, 0, 0] = np.clip(pts[:, 0, 0], 0, max(0, width - 1))
    pts[:, 0, 1] = np.clip(pts[:, 0, 1], 0, max(0, height - 1))
    cv2.fillPoly(mask, [pts], 255)
    contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        raise ValueError("Supplied polygon has zero enclosed area.")
    largest = max(contours, key=cv2.contourArea)
    if cv2.contourArea(largest) < 16.0:
        raise ValueError("Supplied polygon area is too small.")
    return mask, largest


def segment_working_image(
    working_bytes: bytes,
    config: SegmentationConfig | None = None,
) -> SegmentationOutput:
    """Detect and extract one or more fragments cleanly from a preprocessed working image."""
    started = time.perf_counter()
    cfg = config or SegmentationConfig()
    rgb = _decode_rgb(working_bytes)
    h, w = rgb.shape[:2]

    effective_mode = cfg.upload_type if cfg.segmentation_mode == "automatic" else cfg.segmentation_mode
    fg_mask, bg_label = estimate_foreground_mask(rgb, upload_type=effective_mode)

    allow_split = effective_mode == "combined" and cfg.detect_overlapping_pieces
    components = extract_candidate_components(
        fg_mask,
        minimum_fragment_area=cfg.minimum_fragment_area,
        allow_touching_split=allow_split,
    )

    # For individual uploads, consolidate small dark-ink specks around a single fragment,
    # BUT keep clearly separated substantial pieces if multiple fragments were photographed together.
    if effective_mode == "individual":
        if not components and h * w >= cfg.minimum_fragment_area:
            full_contour = np.array([[[0, 0]], [[w - 1, 0]], [[w - 1, h - 1]], [[0, h - 1]]], dtype=np.int32)
            full_mask = np.full((h, w), 255, dtype=np.uint8)
            fragments = [extract_fragment_data(1, rgb, full_contour, full_mask, padding_px=0)]
        else:
            areas = [float(cv2.contourArea(c.contour)) for c in components]
            max_area = max(areas)
            substantial = [
                comp
                for comp, area in zip(components, areas)
                if area >= max(float(cfg.minimum_fragment_area), 0.12 * max_area)
            ]
            chosen = substantial if len(substantial) >= 2 else [max(components, key=lambda c: float(cv2.contourArea(c.contour)))]
            fragments = [
                extract_fragment_data(
                    idx,
                    rgb,
                    comp.contour,
                    comp.mask,
                    padding_px=cfg.padding_px,
                    is_touching_split=comp.is_touching_split,
                    is_overlapping_suspect=comp.is_overlapping_suspect,
                )
                for idx, comp in enumerate(chosen, start=1)
            ]
    else:
        fragments = [
            extract_fragment_data(
                idx,
                rgb,
                comp.contour,
                comp.mask,
                padding_px=cfg.padding_px,
                is_touching_split=comp.is_touching_split,
                is_overlapping_suspect=comp.is_overlapping_suspect,
            )
            for idx, comp in enumerate(components, start=1)
        ]

    overlay_png = render_segmentation_overlay(rgb, [f.metadata for f in fragments])
    elapsed_ms = round((time.perf_counter() - started) * 1000.0, 2)

    return SegmentationOutput(
        algorithm_version=SEGMENTATION_VERSION,
        working_width=w,
        working_height=h,
        background_type=bg_label,
        overlay_png_bytes=overlay_png,
        fragments=fragments,
        processing_ms=elapsed_ms,
    )


def extract_single_polygon_fragment(
    working_bytes: bytes,
    polygon: list[list[float]],
    padding_px: int = 8,
    index: int = 1,
) -> SegmentedFragmentData:
    """Re-extract cutout RGBA + mask from a manually corrected polygon."""
    rgb = _decode_rgb(working_bytes)
    h, w = rgb.shape[:2]
    mask, contour = _rasterize_polygon_mask(w, h, polygon)
    return extract_fragment_data(index, rgb, contour, mask, padding_px=padding_px)


def split_fragment_by_cut_line(
    working_bytes: bytes,
    polygon: list[list[float]],
    cut_start: list[float],
    cut_end: list[float],
    minimum_fragment_area: int = 200,
    padding_px: int = 8,
) -> list[SegmentedFragmentData]:
    """Split a fragment mask along a straight cut line segment into 2 separate fragment crops."""
    rgb = _decode_rgb(working_bytes)
    h, w = rgb.shape[:2]
    mask, _ = _rasterize_polygon_mask(w, h, polygon)

    p1 = (int(round(cut_start[0])), int(round(cut_start[1])))
    p2 = (int(round(cut_end[0])), int(round(cut_end[1])))
    # Draw cut slit of width 3 pixels so the connected component cleanly separates along the line.
    cv2.line(mask, p1, p2, 0, thickness=3)

    contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    valid = sorted(
        [c for c in contours if float(cv2.contourArea(c)) >= max(64.0, float(minimum_fragment_area))],
        key=lambda c: float(cv2.contourArea(c)),
        reverse=True,
    )
    if len(valid) < 2:
        raise ValueError("Cut line did not divide the fragment into at least two valid regions.")

    # Take the top two split pieces sorted deterministically top-left to bottom-right.
    top_two = sorted(valid[:2], key=lambda c: (cv2.boundingRect(c)[1] // 40, cv2.boundingRect(c)[0]))
    extracted: list[SegmentedFragmentData] = []
    for idx, cnt in enumerate(top_two, start=1):
        part_mask = np.zeros_like(mask)
        cv2.drawContours(part_mask, [cnt], -1, 255, thickness=cv2.FILLED)
        extracted.append(extract_fragment_data(idx, rgb, cnt, part_mask, padding_px=padding_px))
    return extracted


def merge_fragment_polygons(
    working_bytes: bytes,
    polygons: list[list[list[float]]],
    padding_px: int = 8,
) -> SegmentedFragmentData:
    """Merge 2+ fragment polygons on the same upload into one unified contour, crop, and mask."""
    if len(polygons) < 2:
        raise ValueError("At least two fragment boundaries are required to merge.")

    rgb = _decode_rgb(working_bytes)
    h, w = rgb.shape[:2]
    union_mask = np.zeros((h, w), dtype=np.uint8)
    for poly in polygons:
        part_mask, _ = _rasterize_polygon_mask(w, h, poly)
        union_mask = cv2.bitwise_or(union_mask, part_mask)

    # Bridge tiny 1-4px morphological gap between adjacent masks before finding outer boundary.
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7))
    closed = cv2.morphologyEx(union_mask, cv2.MORPH_CLOSE, kernel)
    contours, _ = cv2.findContours(closed, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not contours:
        raise ValueError("Merged fragments produced an empty region.")
    largest = max(contours, key=cv2.contourArea)
    final_mask = np.zeros_like(closed)
    cv2.drawContours(final_mask, [largest], -1, 255, thickness=cv2.FILLED)
    return extract_fragment_data(1, rgb, largest, final_mask, padding_px=padding_px)
