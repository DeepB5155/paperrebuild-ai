"""Tests for Phase 8 masked feature extraction and PaddleOCR PP-OCRv4 integration."""

from __future__ import annotations

import hashlib
import io

import cv2
from fastapi.testclient import TestClient
import numpy as np
from PIL import Image, ImageDraw, ImageFont

from app.feature_extraction import FEATURE_VERSION, extract_fragment_features
from app.main import app
from app.storage import get_object_storage


class InMemoryStorage:
    """In-memory object store double."""

    def __init__(self) -> None:
        self.objects: dict[str, bytes] = {}

    def get_object_bytes(self, object_key: str) -> bytes:
        if object_key not in self.objects:
            raise KeyError(object_key)
        return self.objects[object_key]

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None:
        self.objects[object_key] = data


def _encode_rgba_and_mask(rgb: np.ndarray, mask: np.ndarray) -> tuple[bytes, bytes]:
    rgba = np.dstack([rgb, mask])
    buf_img = io.BytesIO()
    Image.fromarray(rgba).save(buf_img, format="PNG")
    buf_mask = io.BytesIO()
    Image.fromarray(mask).save(buf_mask, format="PNG")
    return buf_img.getvalue(), buf_mask.getvalue()


def _make_printed_text_fragment() -> tuple[np.ndarray, np.ndarray]:
    h, w = 240, 560
    rgb = np.full((h, w, 3), 245, dtype=np.uint8)
    img = Image.fromarray(rgb)
    draw = ImageDraw.Draw(img)
    try:
        font = ImageFont.truetype("arial.ttf", 34)
    except Exception:
        font = ImageFont.load_default(size=32) if hasattr(ImageFont, "load_default") else ImageFont.load_default()
    draw.text((48, 55), "CONTRACT CLAUSE 14", fill=(18, 18, 22), font=font)
    draw.text((48, 125), "INVOICE TOTAL 4820", fill=(18, 18, 22), font=font)
    mask = np.full((h, w), 255, dtype=np.uint8)
    return np.array(img, dtype=np.uint8), mask


def test_printed_text_ocr_reproducibility_and_original_preservation() -> None:
    rgb, mask = _make_printed_text_fragment()
    cutout_bytes, mask_bytes = _encode_rgba_and_mask(rgb, mask)
    expected_sha = hashlib.sha256(cutout_bytes).hexdigest()

    out1 = extract_fragment_features("f1", "P01-F0001", cutout_bytes, mask_bytes, ocr_enabled=True)
    out2 = extract_fragment_features("f1", "P01-F0001", cutout_bytes, mask_bytes, ocr_enabled=True)

    r1 = out1.report
    assert r1.feature_version == FEATURE_VERSION
    assert r1.feature_hash == out2.report.feature_hash
    assert hashlib.sha256(cutout_bytes).hexdigest() == expected_sha
    assert out1.debug_overlay_png_bytes.startswith(b"\x89PNG\r\n\x1a\n")

    assert r1.ocr.ocr_available is True
    assert r1.ocr.status == "completed"
    assert r1.ocr.box_count >= 1
    assert "CONTRACT" in r1.ocr.recognized_text.upper() or "INVOICE" in r1.ocr.recognized_text.upper()
    assert r1.ocr.mean_confidence > 0.5
    assert "supporting evidence only" in r1.ocr.limitations.lower()
    assert r1.edges.overall_edge_class == "straight"
    assert r1.geometry.corner_count == 4


def test_mask_isolation_prevents_background_leak() -> None:
    h, w = 200, 300
    mask = np.zeros((h, w), dtype=np.uint8)
    # Irregular torn mask interior
    poly = np.array([[40, 30], [250, 40], [260, 165], [140, 180], [35, 145]], dtype=np.int32)
    cv2.fillPoly(mask, [poly], 255)

    paper_a = np.full((h, w, 3), [10, 255, 10], dtype=np.uint8)  # Bright green surrounding pixels
    paper_b = np.full((h, w, 3), [5, 5, 5], dtype=np.uint8)       # Pitch black surrounding pixels

    # Identical interior content inside mask
    for arr in (paper_a, paper_b):
        arr[mask > 0] = [236, 232, 224]
        cv2.line(arr, (70, 95), (220, 95), (25, 25, 25), 4)

    cut_a, m_a = _encode_rgba_and_mask(paper_a, mask)
    cut_b, m_b = _encode_rgba_and_mask(paper_b, mask)

    rep_a = extract_fragment_features("fa", "P01-F0001", cut_a, m_a, ocr_enabled=False).report
    rep_b = extract_fragment_features("fb", "P01-F0002", cut_b, m_b, ocr_enabled=False).report

    assert rep_a.feature_hash == rep_b.feature_hash
    assert rep_a.visual.rgb_histogram_24 == rep_b.visual.rgb_histogram_24
    assert rep_a.visual.lab_mean == rep_b.visual.lab_mean
    assert rep_a.quality_indicators.background_leak_prevented is True


def test_table_diagram_photographic_and_handwriting_edge_cases() -> None:
    # 1. Tabular fragment
    tbl = np.full((260, 360, 3), 240, dtype=np.uint8)
    for y in (50, 110, 170, 220):
        cv2.line(tbl, (25, y), (335, y), (20, 20, 20), 3)
    for x in (40, 140, 240, 320):
        cv2.line(tbl, (x, 40), (x, 230), (20, 20, 20), 3)
    cut_t, mask_t = _encode_rgba_and_mask(tbl, np.full((260, 360), 255, dtype=np.uint8))
    rep_t = extract_fragment_features("ft", "P01-F0003", cut_t, mask_t, ocr_enabled=False).report
    assert rep_t.visual.table_line_count >= 4
    assert "tabular" in rep_t.visual.content_type_hints

    # 2. Diagram / schematic fragment
    diag = np.full((240, 300, 3), 242, dtype=np.uint8)
    cv2.circle(diag, (150, 120), 65, (20, 20, 20), 3)
    cv2.line(diag, (40, 40), (260, 200), (20, 20, 20), 3)
    cv2.line(diag, (260, 40), (40, 200), (20, 20, 20), 3)
    cut_d, mask_d = _encode_rgba_and_mask(diag, np.full((240, 300), 255, dtype=np.uint8))
    rep_d = extract_fragment_features("fd", "P01-F0004", cut_d, mask_d, ocr_enabled=False).report
    assert rep_d.visual.diagram_stroke_density > 0.02

    # 3. Rich photographic / image region fragment
    photo = np.zeros((220, 220, 3), dtype=np.uint8)
    xs = np.linspace(0, 255, 220, dtype=np.uint8)
    photo[:, :, 0] = xs[None, :]
    photo[:, :, 1] = xs[:, None]
    photo[:, :, 2] = 180
    cv2.circle(photo, (110, 110), 50, (30, 210, 90), -1)
    cut_p, mask_p = _encode_rgba_and_mask(photo, np.full((220, 220), 255, dtype=np.uint8))
    rep_p = extract_fragment_features("fp", "P01-F0005", cut_p, mask_p, ocr_enabled=False).report
    assert rep_p.visual.photographic_region_ratio > 0.25

    # 4. Synthetic noisy cursive / low-res OCR failure & limitation reporting
    tiny = np.full((24, 24, 3), 220, dtype=np.uint8)
    cut_tiny, mask_tiny = _encode_rgba_and_mask(tiny, np.full((24, 24), 255, dtype=np.uint8))
    rep_tiny = extract_fragment_features("fs", "P01-F0006", cut_tiny, mask_tiny, ocr_enabled=True).report
    assert rep_tiny.ocr.status == "skipped_low_resolution"
    assert rep_tiny.quality_indicators.is_low_resolution_for_ocr is True
    assert "ocr:skipped_low_resolution" in rep_tiny.quality_indicators.missing_signals


def test_extract_features_api_endpoint_stores_debug_overlay() -> None:
    rgb, mask = _make_printed_text_fragment()
    cutout_bytes, mask_bytes = _encode_rgba_and_mask(rgb, mask)
    img_key = "projects/p1/pages/pg1/fragments/f1/cutout.png"
    mask_key = "projects/p1/pages/pg1/fragments/f1/mask.png"

    storage = InMemoryStorage()
    storage.objects[img_key] = cutout_bytes
    storage.objects[mask_key] = mask_bytes

    app.dependency_overrides[get_object_storage] = lambda: storage
    try:
        client = TestClient(app)
        resp = client.post(
            "/api/v1/features/extract",
            json={
                "fragment_id": "f1",
                "fragment_code": "P01-F0001",
                "page_id": "pg1",
                "project_id": "p1",
                "image_storage_key": img_key,
                "mask_storage_key": mask_key,
                "ocr_enabled": True,
            },
        )
        assert resp.status_code == 200
        body = resp.json()
        assert body["debug_overlay_storage_key"] in storage.objects
        assert body["report"]["fragment_code"] == "P01-F0001"
        assert body["report"]["ocr"]["status"] == "completed"
    finally:
        app.dependency_overrides.clear()
