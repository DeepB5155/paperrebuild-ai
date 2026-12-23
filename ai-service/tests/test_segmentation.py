"""Tests for Phase 7 fragment segmentation: individual, combined, touching, shadowed, textured, edit/split/merge."""

from __future__ import annotations

import hashlib
import io

import cv2
from fastapi.testclient import TestClient
import numpy as np
from PIL import Image

from app.main import app
from app.preprocessing.perspective import apply_homography_point
from app.segmentation import (
    SegmentationConfig,
    extract_single_polygon_fragment,
    merge_fragment_polygons,
    segment_working_image,
    split_fragment_by_cut_line,
)
from app.storage import get_object_storage


class InMemoryStorage:
    """Isolated storage double verifying original images remain untouched."""

    def __init__(self) -> None:
        self.objects: dict[str, bytes] = {}

    def get_object_bytes(self, object_key: str) -> bytes:
        if object_key not in self.objects:
            raise KeyError(object_key)
        return self.objects[object_key]

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None:
        self.objects[object_key] = data


def _encode_png(rgb: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(rgb).save(buf, format="PNG")
    return buf.getvalue()


def test_individual_and_combined_straight_vs_torn_and_coordinate_transforms() -> None:
    # Dark mat with 2 fragments: top-left straight rectangle + bottom-right torn jagged shape
    canvas = np.full((600, 800, 3), 30, dtype=np.uint8)
    # 1) Straight piece
    cv2.rectangle(canvas, (60, 60), (310, 260), (240, 238, 230), thickness=-1)
    cv2.line(canvas, (90, 120), (280, 120), (25, 25, 25), 3)

    # 2) Jagged torn polygon
    torn = np.array([
        [430, 300], [500, 290], [530, 315], [565, 285], [615, 310], [670, 295],
        [690, 360], [665, 405], [700, 455], [660, 520], [590, 505], [540, 535],
        [490, 500], [440, 525], [415, 450], [445, 395],
    ], dtype=np.int32)
    cv2.fillPoly(canvas, [torn], (238, 235, 224))
    cv2.line(canvas, (470, 410), (630, 410), (20, 20, 20), 3)

    out = segment_working_image(_encode_png(canvas), SegmentationConfig(upload_type="combined"))
    assert len(out.fragments) == 2

    # Even if uploaded with upload_type="individual", multiple substantial separated pieces are still detected
    auto_multi = segment_working_image(_encode_png(canvas), SegmentationConfig(upload_type="individual"))
    assert len(auto_multi.fragments) == 2

    edge_types = [f.metadata.edge_type for f in out.fragments]
    assert "straight" in edge_types
    assert any(et in ("irregular", "mixed") for et in edge_types)

    for frag in out.fragments:
        assert frag.crop_rgba_png_bytes.startswith(b"\x89PNG\r\n\x1a\n")
        assert frag.mask_png_bytes.startswith(b"\x89PNG\r\n\x1a\n")
        # Verify alpha channel exists on crop PNG
        with Image.open(io.BytesIO(frag.crop_rgba_png_bytes)) as crop_img:
            assert crop_img.mode == "RGBA"
        # Verify bidirectional transform matches first local polygon point
        lx, ly = frag.metadata.local_polygon[0]
        sx, sy = apply_homography_point(frag.metadata.fragment_to_source_matrix, lx, ly)
        ox, oy = frag.metadata.source_polygon[0]
        assert abs(sx - ox) < 1e-4 and abs(sy - oy) < 1e-4


def test_touching_fragments_split_on_combined_photo() -> None:
    # Two rectangles touching at a narrow bridge in center
    canvas = np.full((480, 720, 3), 28, dtype=np.uint8)
    cv2.rectangle(canvas, (70, 120), (330, 340), (242, 240, 235), thickness=-1)
    cv2.rectangle(canvas, (355, 130), (630, 350), (240, 238, 233), thickness=-1)
    # Narrow 30px tall bridge touching between them
    cv2.rectangle(canvas, (325, 215), (360, 245), (240, 238, 233), thickness=-1)

    out = segment_working_image(
        _encode_png(canvas),
        SegmentationConfig(upload_type="combined", detect_overlapping_pieces=True),
    )
    assert len(out.fragments) == 2
    assert all(f.metadata.is_touching_split for f in out.fragments)


def test_shadowed_and_textured_background_segmentation() -> None:
    # Textured medium wood/desk background with a cast shadow + diagonal illumination gradient
    h, w = 520, 680
    rng = np.random.default_rng(42)
    base = np.full((h, w, 3), [95, 76, 58], dtype=np.float32)
    # Sinusoidal wood grain + slight noise
    xs = np.linspace(0, 20 * np.pi, w)[None, :]
    grain = (6.0 * np.sin(xs))[:, :, None]
    noise = rng.normal(0.0, 3.0, (h, w, 3))
    canvas = np.clip(base + grain + noise, 0, 255).astype(np.float32)

    # Dark cast shadow next to where paper goes
    cv2.rectangle(canvas, (170, 135), (510, 415), (50, 40, 30), thickness=-1)
    # Bright cream paper fragment on top
    cv2.rectangle(canvas, (150, 110), (490, 380), (235, 230, 218), thickness=-1)
    # Subtle lighting falloff across whole image
    illum = np.tile(np.linspace(0.75, 1.05, w), (h, 1))[:, :, None]
    final_rgb = np.clip(canvas * illum, 0, 255).astype(np.uint8)

    out = segment_working_image(
        _encode_png(final_rgb),
        SegmentationConfig(upload_type="individual"),
    )
    assert len(out.fragments) == 1
    b = out.fragments[0].metadata.bounding_box
    assert 300 <= b.width <= 380
    assert 240 <= b.height <= 310


def test_manual_polygon_edit_split_merge_and_api_endpoints() -> None:
    canvas = np.full((420, 620, 3), 24, dtype=np.uint8)
    cv2.rectangle(canvas, (80, 80), (260, 300), (242, 240, 232), thickness=-1)
    cv2.rectangle(canvas, (300, 80), (500, 300), (242, 240, 232), thickness=-1)
    raw = _encode_png(canvas)
    sha = hashlib.sha256(raw).hexdigest()

    # Unit pipeline: edit polygon -> split horizontally -> merge back cleanly
    edited = extract_single_polygon_fragment(raw, [[80, 80], [500, 80], [500, 300], [80, 300]], padding_px=4)
    assert edited.metadata.bounding_box.width >= 420

    parts = split_fragment_by_cut_line(
        raw,
        [[80, 80], [500, 80], [500, 300], [80, 300]],
        cut_start=[280.0, 60.0],
        cut_end=[280.0, 320.0],
        minimum_fragment_area=500,
    )
    assert len(parts) == 2

    merged = merge_fragment_polygons(
        raw,
        [parts[0].metadata.source_polygon, parts[1].metadata.source_polygon],
    )
    assert merged.metadata.bounding_box.width >= 400

    # FastAPI endpoints with fake storage
    storage = InMemoryStorage()
    working_key = "projects/p1/uploads/u1/preprocessed/v1/working.png"
    storage.objects[working_key] = raw

    app.dependency_overrides[get_object_storage] = lambda: storage
    try:
        client = TestClient(app)
        detect_resp = client.post(
            "/api/v1/segmentation/detect",
            json={
                "upload_id": "u1",
                "project_id": "p1",
                "page_id": "pg1",
                "working_storage_key": working_key,
                "config": {"upload_type": "combined", "minimum_fragment_area": 500},
            },
        )
        assert detect_resp.status_code == 200
        det = detect_resp.json()
        assert len(det["fragments"]) == 2
        assert det["overlay_storage_key"] in storage.objects
        # Original working image untouched
        assert hashlib.sha256(storage.objects[working_key]).hexdigest() == sha

        poly0 = det["fragments"][0]["metadata"]["source_polygon"]
        split_resp = client.post(
            "/api/v1/segmentation/split",
            json={
                "upload_id": "u1",
                "project_id": "p1",
                "page_id": "pg1",
                "working_storage_key": working_key,
                "polygon": poly0,
                "cut_start": [170.0, 60.0],
                "cut_end": [170.0, 320.0],
                "minimum_fragment_area": 200,
            },
        )
        assert split_resp.status_code == 200
        assert len(split_resp.json()["fragments"]) == 2

        merge_resp = client.post(
            "/api/v1/segmentation/merge",
            json={
                "upload_id": "u1",
                "project_id": "p1",
                "page_id": "pg1",
                "working_storage_key": working_key,
                "polygons": [f["metadata"]["source_polygon"] for f in det["fragments"]],
            },
        )
        assert merge_resp.status_code == 200
        assert merge_resp.json()["image_storage_key"] in storage.objects
    finally:
        app.dependency_overrides.clear()


def test_concave_t_shape_does_not_shed_l_shaped_rim() -> None:
    canvas = np.full((480, 640, 3), 30, dtype=np.uint8)
    # Single concave T-shaped torn fragment with a notch along the top edge
    pts = np.array(
        [
            [140, 110],
            [260, 120],
            [300, 155],
            [340, 120],
            [470, 115],
            [455, 215],
            [365, 215],
            [355, 365],
            [245, 365],
            [240, 215],
            [145, 210],
        ],
        dtype=np.int32,
    )
    cv2.fillPoly(canvas, [pts], (240, 238, 232))

    out = segment_working_image(
        _encode_png(canvas),
        SegmentationConfig(upload_type="combined", detect_overlapping_pieces=True),
    )
    assert len(out.fragments) == 1
    assert not out.fragments[0].metadata.is_touching_split
