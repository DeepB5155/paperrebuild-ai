"""Phase 11 tests for deterministic original-pixel rendering, provenance, and validation."""

from __future__ import annotations

import io

from fastapi.testclient import TestClient
import numpy as np
from PIL import Image

from app.main import app
from app.rendering import (
    RenderCanvasSpec,
    RenderFragmentInput,
    RenderUnplacedInput,
    render_original_pixel_composite,
    trace_canvas_pixel,
)
from app.storage import get_object_storage


class _InMemoryStorage:
    def __init__(self) -> None:
        self.objects: dict[str, bytes] = {}

    def get_object_bytes(self, object_key: str) -> bytes:
        if object_key not in self.objects:
            raise KeyError(object_key)
        return self.objects[object_key]

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None:
        self.objects[object_key] = data


def _make_encoded_cutout(w: int, h: int, fill_rgb: tuple[int, int, int], with_hole_border: bool = True) -> tuple[bytes, bytes, np.ndarray]:
    rgb = np.zeros((h, w, 3), dtype=np.uint8)
    mask = np.zeros((h, w), dtype=np.uint8)
    if with_hole_border:
        # Leave 4px border masked out (non-paper background) + paint inner rectangle with unique pixel gradient
        mask[4 : h - 4, 4 : w - 4] = 255
        # Give background outside mask bright magenta noise to prove mask strictly excludes it
        rgb[:, :] = (255, 0, 255)
        rgb[4 : h - 4, 4 : w - 4] = fill_rgb
        rgb[10, 10] = (17, 123, 211)
    else:
        mask[:, :] = 255
        rgb[:, :] = fill_rgb

    img_buf = io.BytesIO()
    Image.fromarray(np.dstack([rgb, mask]), mode="RGBA").save(img_buf, format="PNG")
    mask_buf = io.BytesIO()
    Image.fromarray(mask, mode="L").save(mask_buf, format="PNG")
    return img_buf.getvalue(), mask_buf.getvalue(), rgb


def test_pixel_provenance_mask_exclusion_gap_preservation_and_reproducibility():
    """Verify every visible pixel traces to source cutout, background/gaps stay transparent, and SHA matches."""
    img1, mask1, rgb1 = _make_encoded_cutout(60, 50, (240, 232, 214))
    img2, mask2, rgb2 = _make_encoded_cutout(60, 50, (205, 224, 240))

    placements = [
        RenderFragmentInput(
            fragment_id="f1",
            fragment_code="P01-F0001",
            source_upload_id="up-1",
            source_upload_checksum="sha-up-1",
            image_storage_key="k/f1.png",
            mask_storage_key="k/f1_m.png",
            x=20.0,
            y=20.0,
            rotation=0.0,
            scale=1.0,
            confidence=0.92,
            component_id="C01",
            width=60,
            height=50,
        ),
        RenderFragmentInput(
            fragment_id="f2",
            fragment_code="P01-F0002",
            source_upload_id="up-2",
            source_upload_checksum="sha-up-2",
            image_storage_key="k/f2.png",
            mask_storage_key="k/f2_m.png",
            x=120.0,
            y=20.0,
            rotation=0.0,
            scale=1.0,
            confidence=0.89,
            component_id="C01",
            width=60,
            height=50,
        ),
    ]
    canvas = RenderCanvasSpec(min_x=0, min_y=0, max_x=220, max_y=110, width=220, height=110)
    assets = {"f1": (img1, mask1), "f2": (img2, mask2)}

    b1 = render_original_pixel_composite(placements, [], canvas, assets)
    b2 = render_original_pixel_composite(placements, [], canvas, assets)

    assert b1.report.output_sha256 == b2.report.output_sha256
    assert b1.report.preview_sha256 == b2.report.preview_sha256
    assert b1.original_png_bytes == b2.original_png_bytes
    assert b1.report.validation_report.is_valid is True
    assert b1.report.pixel_provenance_summary.untraceable_pixels == 0
    assert b1.report.pixel_provenance_summary.total_visible_pixels > 0

    rendered = np.array(Image.open(io.BytesIO(b1.original_png_bytes)))
    assert rendered.shape == (110, 220, 4)

    # Gap between fragments (x=95, y=45) and excluded border (x=21, y=21) MUST remain transparent
    assert tuple(rendered[45, 95]) == (0, 0, 0, 0)
    assert tuple(rendered[21, 21]) == (0, 0, 0, 0)
    assert trace_canvas_pixel(b1, 95, 45) is None

    # Exact marker pixel at local (10, 10) placed at canvas (30, 30) traces back identically
    assert tuple(rendered[30, 30]) == (17, 123, 211, 255)
    trace = trace_canvas_pixel(b1, 30, 30)
    assert trace == {
        "fragment_id": "f1",
        "fragment_code": "P01-F0001",
        "source_upload_id": "up-1",
        "source_upload_checksum": "sha-up-1",
        "src_x": 10,
        "src_y": 10,
    }
    assert tuple(rgb1[10, 10]) == (17, 123, 211)

    # Fragment 2 inner pixel at canvas (135, 35) traces strictly to up-2 / sha-up-2
    trace2 = trace_canvas_pixel(b1, 135, 35)
    assert trace2 is not None
    assert trace2["fragment_id"] == "f2"
    assert trace2["source_upload_checksum"] == "sha-up-2"
    assert tuple(rendered[35, 135, :3]) == tuple(rgb2[15, 15])


def test_validation_detects_duplicates_overlaps_oob_and_disconnected():
    """Verify duplicate placements, overlaps, OOB bounds, and disconnected/unplaced flags."""
    img1, mask1, _ = _make_encoded_cutout(80, 80, (235, 225, 210), with_hole_border=False)
    img2, mask2, _ = _make_encoded_cutout(80, 80, (215, 230, 240), with_hole_border=False)

    f1 = RenderFragmentInput(
        fragment_id="f1",
        fragment_code="P01-F0001",
        source_upload_id="up-1",
        source_upload_checksum="sha-1",
        image_storage_key="k/1.png",
        x=10.0,
        y=10.0,
        rotation=0.0,
        scale=1.0,
        confidence=0.95,
        component_id="C01",
        width=80,
        height=80,
    )
    f2_overlap_and_oob = RenderFragmentInput(
        fragment_id="f2",
        fragment_code="P01-F0002",
        source_upload_id="up-1",
        source_upload_checksum="sha-1",
        image_storage_key="k/2.png",
        x=50.0,
        y=50.0,
        rotation=0.0,
        scale=1.0,
        confidence=0.55,
        component_id="C02",
        width=80,
        height=80,
    )
    # Deliberate duplicate f1 entry + overlapping/oob f2 on compact 110x110 page
    canvas = RenderCanvasSpec(min_x=0, min_y=0, max_x=110, max_y=110, width=110, height=110, target_page_width=110, target_page_height=110)
    bundle = render_original_pixel_composite(
        placements=[f1, f2_overlap_and_oob, f1],
        unplaced=[RenderUnplacedInput(fragment_id="f3", fragment_code="P01-F0003", reason="no_viable_candidates")],
        canvas=canvas,
        loaded_assets={"f1": (img1, mask1), "f2": (img2, mask2)},
    )

    val = bundle.report.validation_report
    assert val.has_duplicates is True
    assert val.duplicate_fragment_ids == ["f1"]
    assert val.overlap_pixel_count > 0
    assert len(val.overlap_conflicts) == 1
    assert "f2" in val.out_of_bounds_fragment_ids
    assert val.out_of_bounds_pixel_count > 0
    assert val.disconnected_component_count == 2
    assert val.unplaced_fragment_count == 1
    assert "f2" in val.low_confidence_fragment_ids
    assert val.is_valid is False


def test_render_original_http_endpoint_stores_artifacts():
    """Verify POST /api/v1/rendering/original reads cutouts/masks from storage and saves PNG artifacts."""
    storage = _InMemoryStorage()
    img1, mask1, _ = _make_encoded_cutout(50, 40, (240, 236, 224))
    storage.put_object_bytes("frag/1/cutout.png", img1)
    storage.put_object_bytes("frag/1/mask.png", mask1)

    app.dependency_overrides[get_object_storage] = lambda: storage
    try:
        client = TestClient(app)
        resp = client.post(
            "/api/v1/rendering/original",
            json={
                "project_id": "proj-1",
                "page_id": "page-1",
                "version_id": "ver-1",
                "placements": [
                    {
                        "fragment_id": "f1",
                        "fragment_code": "P01-F0001",
                        "source_upload_id": "up-1",
                        "source_upload_checksum": "abc123",
                        "image_storage_key": "frag/1/cutout.png",
                        "mask_storage_key": "frag/1/mask.png",
                        "x": 10.0,
                        "y": 10.0,
                        "rotation": 0.0,
                        "scale": 1.0,
                        "confidence": 0.9,
                        "width": 50,
                        "height": 40,
                    }
                ],
                "canvas": {"min_x": 0, "min_y": 0, "max_x": 100, "max_y": 80, "width": 100, "height": 80},
            },
        )
    finally:
        app.dependency_overrides.clear()

    assert resp.status_code == 200
    body = resp.json()
    orig_key = body["original_output_storage_key"]
    prev_key = body["preview_output_storage_key"]
    assert orig_key in storage.objects
    assert prev_key in storage.objects
    assert body["report"]["pixel_provenance_summary"]["untraceable_pixels"] == 0


def test_seamless_mode_harmonizes_exposure_and_bridges_micro_gap() -> None:
    """Verify seamless_mode generates a tone-harmonized, seam-blended composite while keeping original immutable."""
    storage = _InMemoryStorage()
    img1, mask1, _ = _make_encoded_cutout(60, 80, (244, 240, 232))
    # Darker exposure right piece touching within a 2px gap
    img2, mask2, _ = _make_encoded_cutout(60, 80, (205, 200, 190))
    storage.put_object_bytes("frag/1/cutout.png", img1)
    storage.put_object_bytes("frag/1/mask.png", mask1)
    storage.put_object_bytes("frag/2/cutout.png", img2)
    storage.put_object_bytes("frag/2/mask.png", mask2)

    app.dependency_overrides[get_object_storage] = lambda: storage
    try:
        client = TestClient(app)
        resp = client.post(
            "/api/v1/rendering/original",
            json={
                "project_id": "proj-1",
                "page_id": "page-1",
                "version_id": "ver-seamless",
                "placements": [
                    {
                        "fragment_id": "f1",
                        "fragment_code": "P01-F0001",
                        "source_upload_id": "up-1",
                        "source_upload_checksum": "chk1",
                        "image_storage_key": "frag/1/cutout.png",
                        "mask_storage_key": "frag/1/mask.png",
                        "x": 10.0,
                        "y": 10.0,
                        "rotation": 0.0,
                        "scale": 1.0,
                        "confidence": 0.95,
                        "width": 60,
                        "height": 80,
                    },
                    {
                        "fragment_id": "f2",
                        "fragment_code": "P01-F0002",
                        "source_upload_id": "up-2",
                        "source_upload_checksum": "chk2",
                        "image_storage_key": "frag/2/cutout.png",
                        "mask_storage_key": "frag/2/mask.png",
                        "x": 64.0,
                        "y": 10.0,
                        "rotation": 0.0,
                        "scale": 1.0,
                        "confidence": 0.90,
                        "width": 60,
                        "height": 80,
                    },
                ],
                "canvas": {"min_x": 0, "min_y": 0, "max_x": 150, "max_y": 100, "width": 150, "height": 100},
                "config": {"seamless_mode": True, "seam_refine_px": 3, "equalize_exposure": True, "feather_radius_px": 2.5},
            },
        )
    finally:
        app.dependency_overrides.clear()

    assert resp.status_code == 200
    body = resp.json()
    seamless_key = body["seamless_output_storage_key"]
    assert seamless_key is not None and seamless_key in storage.objects
    assert body["report"]["seamless_sha256"] is not None
    # Immutable original stays strictly traceable
    assert body["report"]["pixel_provenance_summary"]["untraceable_pixels"] == 0

    seamless_arr = np.array(Image.open(io.BytesIO(storage.objects[seamless_key])))
    # Right piece brightness is harmonized upward toward left piece & seam pixel is non-transparent
    right_mean = float(seamless_arr[45, 95, :3].mean())
    left_mean = float(seamless_arr[45, 35, :3].mean())
    assert abs(left_mean - right_mean) < 28.0
    assert seamless_arr[45, 66, 3] == 255


def test_stitch_components_merges_two_halves_into_compact_sheet():
    """Two strong horizontal halves (C01 & C02) placed side-by-side should stack hierarchically when stitch_components=True."""
    from app.rendering.compositor import render_original_pixel_composite
    from app.rendering.models import RenderCanvasSpec, RenderConfig, RenderFragmentInput

    storage: dict[str, tuple[bytes, bytes]] = {}
    for fid in ("f1", "f2", "f3", "f4"):
        img = np.full((60, 120, 3), 232, dtype=np.uint8)
        msk = np.full((60, 120), 255, dtype=np.uint8)
        img_buf = io.BytesIO()
        msk_buf = io.BytesIO()
        Image.fromarray(img).save(img_buf, format="PNG")
        Image.fromarray(msk).save(msk_buf, format="PNG")
        storage[fid] = (img_buf.getvalue(), msk_buf.getvalue())

    placements = [
        RenderFragmentInput(
            fragment_id="f1", fragment_code="P01-F0001", source_upload_id="u1", source_upload_checksum="c1",
            image_storage_key="k", x=10.0, y=10.0, rotation=0.0, confidence=0.92, component_id="C01",
            width=120, height=60, ocr_orientation_deg=0.0,
        ),
        RenderFragmentInput(
            fragment_id="f2", fragment_code="P01-F0002", source_upload_id="u2", source_upload_checksum="c2",
            image_storage_key="k", x=130.0, y=10.0, rotation=0.0, confidence=0.91, component_id="C01",
            width=120, height=60, ocr_orientation_deg=0.0,
        ),
        RenderFragmentInput(
            fragment_id="f3", fragment_code="P01-F0003", source_upload_id="u3", source_upload_checksum="c3",
            image_storage_key="k", x=360.0, y=100.0, rotation=180.0, confidence=0.90, component_id="C02",
            width=120, height=60, ocr_orientation_deg=180.0,
        ),
        RenderFragmentInput(
            fragment_id="f4", fragment_code="P01-F0004", source_upload_id="u4", source_upload_checksum="c4",
            image_storage_key="k", x=480.0, y=100.0, rotation=180.0, confidence=0.89, component_id="C02",
            width=120, height=60, ocr_orientation_deg=180.0,
        ),
    ]
    bundle = render_original_pixel_composite(
        placements,
        [],
        RenderCanvasSpec(min_x=0, min_y=0, max_x=600, max_y=200, width=600, height=200),
        storage,
        RenderConfig(
            interpolation="bilinear",
            seamless_mode=True,
            stitch_components=True,
            crop_to_content=True,
            auto_upright=False,
        ),
    )
    assert bundle.seamless_png_bytes is not None
    arr = np.array(Image.open(io.BytesIO(bundle.seamless_png_bytes)))
    h, w = arr.shape[:2]
    fg_ratio = float(np.count_nonzero(arr[:, :, 3] > 0)) / float(max(1, h * w))
    # Stacked cleanly (~240x120 inside small padding) instead of wide sparse 560x90 gap
    assert w < 320
    assert h >= 100
    assert fg_ratio > 0.65
    # Verify assembly replay snapshots captured initial clusters, merge step, and final seamless page
    stages = [stage for stage, *_ in bundle.assembly_step_frames]
    assert "clusters_initial" in stages
    assert "merge_step" in stages
    assert stages[-1] == "final_seamless"
    for _stage, _title, _desc, png_bytes, _metrics in bundle.assembly_step_frames:
        assert png_bytes.startswith(b"\x89PNG")
