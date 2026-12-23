"""End-to-end Phase 8 masked feature + OCR extraction pipeline and debug overlay rendering."""

from __future__ import annotations

import hashlib
import io
import json
import time

import cv2
import numpy as np
from PIL import Image

from app.feature_extraction.edge_features import extract_edge_features
from app.feature_extraction.geometry import extract_geometry_features
from app.feature_extraction.models import (
    FEATURE_VERSION,
    FeatureExtractionOutput,
    FeatureQualityIndicators,
    FragmentFeatureReport,
)
from app.feature_extraction.visual_features import extract_visual_features
from app.ocr.paddle_engine import PaddleOcrEngine
from app.ocr.text_detection import run_masked_fragment_ocr


def _load_masked_rgb_and_binary_mask(
    cutout_png_bytes: bytes,
    mask_png_bytes: bytes | None,
) -> tuple[np.ndarray, np.ndarray]:
    """Load RGB pixels and authoritative binary mask without modifying inputs."""
    with Image.open(io.BytesIO(cutout_png_bytes)) as img:
        img.load()
        if img.mode == "RGBA":
            rgba = np.array(img, dtype=np.uint8)
            rgb = rgba[:, :, :3].copy()
            alpha_mask = np.where(rgba[:, :, 3] >= 128, np.uint8(255), np.uint8(0))
        else:
            rgb = np.array(img.convert("RGB"), dtype=np.uint8)
            alpha_mask = np.full(rgb.shape[:2], 255, dtype=np.uint8)

    if mask_png_bytes:
        with Image.open(io.BytesIO(mask_png_bytes)) as m_img:
            m_img.load()
            m_gray = np.array(m_img.convert("L"), dtype=np.uint8)
            mask = np.where(m_gray >= 128, np.uint8(255), np.uint8(0))
    else:
        mask = alpha_mask

    # Zero out background pixels in working extraction buffer so surrounding backdrop cannot leak.
    isolated_rgb = np.where(mask[:, :, None] > 0, rgb, np.uint8(255))
    return isolated_rgb, mask


def render_feature_debug_overlay(
    rgb: np.ndarray,
    mask: np.ndarray,
    report: FragmentFeatureReport,
) -> bytes:
    """Render visual debug inspection image showing contour segments, corners, lines, and OCR boxes."""
    canvas = rgb.copy()
    h, w = canvas.shape[:2]

    # Dim masked-out background slightly for clear visual boundary verification
    bg = mask == 0
    canvas[bg] = (24, 30, 42)

    # Edge segments colored by edge class
    for seg in report.edges.segments:
        p1 = (int(round(seg.start_point[0])), int(round(seg.start_point[1])))
        p2 = (int(round(seg.end_point[0])), int(round(seg.end_point[1])))
        color = (
            (52, 211, 153)
            if seg.edge_class == "straight"
            else (251, 191, 36)
            if seg.edge_class == "mixed"
            else (244, 114, 182)
        )
        cv2.line(canvas, p1, p2, color, 2, cv2.LINE_AA)

    # Corners + centroid
    for cx, cy in report.geometry.corners:
        cv2.circle(canvas, (int(round(cx)), int(round(cy))), 4, (56, 189, 248), -1)
    gcx, gcy = report.geometry.centroid
    cv2.drawMarker(
        canvas,
        (int(round(gcx)), int(round(gcy))),
        (250, 204, 21),
        markerType=cv2.MARKER_CROSS,
        markerSize=12,
        thickness=2,
    )

    # Structural/table lines
    for anchor in report.visual.line_continuity_anchors:
        cv2.line(
            canvas,
            (int(round(anchor.x1)), int(round(anchor.y1))),
            (int(round(anchor.x2)), int(round(anchor.y2))),
            (167, 139, 250),
            2,
        )

    # OCR bounding boxes
    for box in report.ocr.boxes:
        pts = np.round(np.array(box.box_polygon, dtype=np.float64)).astype(np.int32).reshape(-1, 1, 2)
        if len(pts) >= 3:
            cv2.polylines(canvas, [pts], isClosed=True, color=(34, 211, 238), thickness=2)

    # Ensure readable minimum size for thumbnail/modal rendering on tiny crops
    if max(w, h) < 240:
        scale = 240.0 / max(w, h, 1)
        canvas = cv2.resize(canvas, (max(1, int(round(w * scale))), max(1, int(round(h * scale)))), interpolation=cv2.INTER_NEAREST)

    bgr = cv2.cvtColor(canvas, cv2.COLOR_RGB2BGR)
    ok, encoded = cv2.imencode(".png", bgr, [cv2.IMWRITE_PNG_COMPRESSION, 6])
    if not ok:
        raise RuntimeError("Failed to encode feature debug visualization PNG.")
    return encoded.tobytes()


def extract_fragment_features(
    fragment_id: str,
    fragment_code: str,
    cutout_png_bytes: bytes,
    mask_png_bytes: bytes | None = None,
    ocr_enabled: bool = True,
    script: str = "latin",
    ocr_engine: PaddleOcrEngine | None = None,
) -> FeatureExtractionOutput:
    """Compute reproducible masked geometry, edge, visual, and OCR descriptors."""
    started = time.perf_counter()
    rgb, mask = _load_masked_rgb_and_binary_mask(cutout_png_bytes, mask_png_bytes)
    h, w = mask.shape[:2]

    geometry, contour = extract_geometry_features(mask)
    edges = extract_edge_features(rgb, mask, contour)
    visual = extract_visual_features(rgb, mask)
    ocr = run_masked_fragment_ocr(rgb, mask, enabled=ocr_enabled, script=script, engine=ocr_engine)

    missing_signals: list[str] = []
    if ocr.status != "completed":
        missing_signals.append(f"ocr:{ocr.status}")
    if visual.keypoint_count == 0:
        missing_signals.append("visual:no_orb_keypoints")
    if visual.table_line_count == 0:
        missing_signals.append("visual:no_table_lines")

    mask_cov = round(float(np.count_nonzero(mask)) / max(float(w * h), 1.0), 4)
    is_low_res = min(w, h) < 48

    score = 45.0
    if geometry.area_px >= 500:
        score += 15.0
    if edges.segments:
        score += 15.0
    if visual.keypoint_count >= 5 or visual.ink_coverage_ratio >= 0.02:
        score += 10.0
    if ocr.status == "completed" and ocr.mean_confidence >= 0.60:
        score += 15.0
    elif ocr.status == "completed":
        score += 8.0
    quality_score = round(float(max(0.0, min(100.0, score))), 1)

    quality_indicators = FeatureQualityIndicators(
        feature_quality_score=quality_score,
        missing_signals=missing_signals,
        mask_coverage_ratio=mask_cov,
        background_leak_prevented=True,
        is_low_resolution_for_ocr=is_low_res,
    )

    canonical_payload = {
        "feature_version": FEATURE_VERSION,
        "geometry": geometry.model_dump(mode="json"),
        "edges": edges.model_dump(mode="json"),
        "visual": visual.model_dump(mode="json"),
        "ocr": ocr.model_dump(mode="json"),
    }
    feature_hash = hashlib.sha256(
        json.dumps(canonical_payload, sort_keys=True, separators=(",", ":")).encode("utf-8")
    ).hexdigest()

    elapsed_ms = round((time.perf_counter() - started) * 1000.0, 2)
    report = FragmentFeatureReport(
        fragment_id=fragment_id,
        fragment_code=fragment_code,
        feature_version=FEATURE_VERSION,
        feature_hash=feature_hash,
        geometry=geometry,
        edges=edges,
        visual=visual,
        ocr=ocr,
        quality_indicators=quality_indicators,
        processing_ms=elapsed_ms,
    )
    debug_png = render_feature_debug_overlay(rgb, mask, report)
    return FeatureExtractionOutput(report=report, debug_overlay_png_bytes=debug_png)
