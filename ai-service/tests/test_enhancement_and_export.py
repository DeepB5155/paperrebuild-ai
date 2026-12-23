"""Phase 13 tests for conventional enhancement, opt-in labeled AI fill, and PNG/JPG/PDF export."""

from __future__ import annotations

import hashlib
import io

from fastapi.testclient import TestClient
import numpy as np
from PIL import Image

from app.enhancement_export import (
    OUTPUT_LABELS,
    EnhancementSettings,
    ExportPageInput,
    ExportSettings,
    FragmentOverlayBox,
    build_export_package,
    enhance_reconstruction_image,
)
from app.main import app
from app.storage import get_object_storage


class _MemoryStore:
    def __init__(self) -> None:
        self.objects: dict[str, bytes] = {}

    def get_object_bytes(self, object_key: str) -> bytes:
        if object_key not in self.objects:
            raise KeyError(object_key)
        return self.objects[object_key]

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None:
        self.objects[object_key] = data


def _make_original_with_center_gap() -> bytes:
    rgba = np.zeros((160, 220, 4), dtype=np.uint8)
    # Left fragment
    rgba[20:140, 20:95, :3] = (232, 226, 212)
    rgba[20:140, 20:95, 3] = 255
    rgba[45:55, 30:85, :3] = (40, 44, 52)
    # Right fragment (center vertical gap [95:125] stays strictly transparent!)
    rgba[20:140, 125:200, :3] = (232, 226, 212)
    rgba[20:140, 125:200, 3] = 255
    rgba[45:55, 135:190, :3] = (40, 44, 52)

    buf = io.BytesIO()
    Image.fromarray(rgba).save(buf, format="PNG")
    return buf.getvalue()


def test_enhancement_preserves_original_and_gaps_and_keeps_ai_fill_opt_in():
    """Verify default enhancement never runs AI fill and preserves transparent missing gaps."""
    orig_bytes = _make_original_with_center_gap()
    orig_sha = hashlib.sha256(orig_bytes).hexdigest()

    bundle = enhance_reconstruction_image(orig_bytes, source_version_id="ver-1")
    assert bundle.report.output_label == OUTPUT_LABELS["enhanced"]
    assert bundle.report.source_original_sha256 == orig_sha
    assert bundle.report.ai_fill_enabled is False
    assert bundle.ai_fill_png_bytes is None
    assert bundle.report.generated_pixel_count == 0

    enh_arr = np.array(Image.open(io.BytesIO(bundle.enhanced_png_bytes)))
    orig_arr = np.array(Image.open(io.BytesIO(orig_bytes)))
    # Alpha channel (including missing gap) stays identical to original
    assert np.array_equal(enh_arr[:, :, 3], orig_arr[:, :, 3])
    assert tuple(enh_arr[80, 110]) == (0, 0, 0, 0)
    # Authoritative input bytes are unchanged
    assert hashlib.sha256(orig_bytes).hexdigest() == orig_sha


def test_opt_in_ai_fill_creates_labeled_derivative_with_region_annotations():
    """Verify opt-in enable_ai_fill creates a clearly labeled separate derivative without altering original."""
    orig_bytes = _make_original_with_center_gap()
    bundle = enhance_reconstruction_image(
        orig_bytes,
        source_version_id="ver-1",
        settings=EnhancementSettings(enable_ai_fill=True),
    )

    assert bundle.report.ai_fill_enabled is True
    assert bundle.report.ai_fill_output_label == OUTPUT_LABELS["ai_fill"]
    assert bundle.ai_fill_png_bytes is not None
    assert bundle.report.generated_pixel_count > 0
    assert len(bundle.report.generated_regions) >= 1
    assert bundle.report.ai_fill_sha256 != bundle.report.enhanced_sha256

    fill_arr = np.array(Image.open(io.BytesIO(bundle.ai_fill_png_bytes)))
    # Center gap was filled and visibly annotated (non-transparent)
    assert fill_arr[80, 110, 3] == 255


def test_multipage_pdf_png_jpg_export_ordering_and_overlays():
    """Verify deterministic multi-page PDF ordering, PNG/JPG export, and optional overlays."""
    p1_bytes = _make_original_with_center_gap()
    p2_bytes = _make_original_with_center_gap()
    loaded = {"p1.png": p1_bytes, "p2.png": p2_bytes}

    # Provide pages intentionally reversed (Page 2 before Page 1) -> must sort deterministically [1, 2]
    pages_in = [
        ExportPageInput(page_id="pg-2", page_number=2, version_id="v-2", version_number=2, image_storage_key="p2.png", output_type="original"),
        ExportPageInput(
            page_id="pg-1",
            page_number=1,
            version_id="v-1",
            version_number=1,
            image_storage_key="p1.png",
            output_type="original",
            fragment_boxes=[FragmentOverlayBox(fragment_code="P01-F0001", x=20, y=20, width=75, height=120, confidence=0.92)],
        ),
    ]

    pdf_bundle = build_export_package(
        "proj-1",
        "exp-pdf",
        pages_in,
        loaded,
        ExportSettings(format="pdf", output_type="original", page_size="a4", dpi=100, include_boundaries=True, include_confidence=True, include_gaps=True),
    )
    assert pdf_bundle.file_bytes.startswith(b"%PDF")
    assert pdf_bundle.result.page_count == 2
    assert [p.page_number for p in pdf_bundle.result.pages] == [1, 2]

    png_bundle = build_export_package("proj-1", "exp-png", [pages_in[1]], loaded, ExportSettings(format="png", output_type="original"))
    assert png_bundle.file_bytes.startswith(b"\x89PNG")
    assert np.array(Image.open(io.BytesIO(png_bundle.file_bytes))).shape[2] == 4

    jpg_bundle = build_export_package("proj-1", "exp-jpg", [pages_in[1]], loaded, ExportSettings(format="jpg", output_type="enhanced", jpg_quality=90))
    assert jpg_bundle.file_bytes.startswith(b"\xff\xd8")


def test_enhancement_and_export_http_endpoints():
    """Verify /api/v1/enhancement/enhance and /api/v1/exports/generate persist outputs in storage cleanly."""
    storage = _MemoryStore()
    orig_bytes = _make_original_with_center_gap()
    storage.put_object_bytes("proj/p1/v1/orig.png", orig_bytes)

    app.dependency_overrides[get_object_storage] = lambda: storage
    try:
        client = TestClient(app)
        enh_resp = client.post(
            "/api/v1/enhancement/enhance",
            json={
                "project_id": "proj-1",
                "page_id": "page-1",
                "source_version_id": "v1",
                "target_version_id": "v2",
                "original_output_storage_key": "proj/p1/v1/orig.png",
                "settings": {"enable_ai_fill": True},
            },
        )
        assert enh_resp.status_code == 200
        enh_data = enh_resp.json()
        assert enh_data["enhanced_output_storage_key"] in storage.objects
        assert enh_data["ai_fill_output_storage_key"] in storage.objects

        exp_resp = client.post(
            "/api/v1/exports/generate",
            json={
                "project_id": "proj-1",
                "export_id": "exp-1",
                "pages": [
                    {
                        "page_id": "page-1",
                        "page_number": 1,
                        "version_id": "v2",
                        "version_number": 2,
                        "image_storage_key": enh_data["enhanced_output_storage_key"],
                        "output_type": "enhanced",
                    }
                ],
                "settings": {"format": "pdf", "output_type": "enhanced", "page_size": "letter", "dpi": 100},
            },
        )
        assert exp_resp.status_code == 200
        exp_data = exp_resp.json()
        assert exp_data["output_storage_key"] in storage.objects
        assert exp_data["output_label"] == OUTPUT_LABELS["enhanced"]
    finally:
        app.dependency_overrides.clear()


def test_clean_output_omits_orange_boxes_and_banner_on_ai_fill():
    """Verify clean_output=True omits debug rectangles and warning bar while recording provenance regions."""
    orig_bytes = _make_original_with_center_gap()
    bundle = enhance_reconstruction_image(
        orig_bytes,
        source_version_id="ver-clean",
        settings=EnhancementSettings(enable_ai_fill=True, clean_output=True),
    )
    assert bundle.ai_fill_png_bytes is not None
    assert len(bundle.report.generated_regions) >= 1
    fill_arr = np.array(Image.open(io.BytesIO(bundle.ai_fill_png_bytes)))
    # Top row was left transparent/clean instead of stamping brown warning banner
    assert fill_arr[5, 5, 3] == 0
    # Center gap was filled cleanly without orange bounding box stroke on left edge
    assert fill_arr[80, 110, 3] == 255


def test_ruled_line_restoration_preserves_original_pixels_and_bridges_gaps() -> None:
    import cv2
    from app.enhancement_export.ruled_line_restore import restore_ruled_lines_and_grain

    h, w = 220, 320
    bgr = np.full((h, w, 3), 242, dtype=np.uint8)
    for y in range(40, 200, 32):
        cv2.line(bgr, (15, y), (w - 15, y), (165, 168, 175), 2)

    fg_mask = np.ones((h, w), dtype=bool)
    # Cut a narrow 16px vertical torn gap down the center
    fg_mask[:, 152:168] = False
    gap_mask = np.where(fg_mask, np.uint8(0), np.uint8(255))
    src = bgr.copy()
    src[~fg_mask] = (242, 242, 242)

    restored, count = restore_ruled_lines_and_grain(
        src,
        fg_mask,
        gap_mask,
        restore_ruled_lines=True,
        restore_paper_grain=True,
    )
    assert count >= 3
    # Original foreground pixels must be byte-for-byte unchanged
    assert np.array_equal(restored[fg_mask], src[fg_mask])
    # Restored ruled lines inside the gap must be noticeably darker than flat paper
    assert float(restored[40, 160].mean()) < float(restored[56, 160].mean()) - 8.0


# Ollama (Option 2) disabled for now — uncomment to re-enable test:
# def test_local_ollama_status_and_text_recovery_mocked(monkeypatch) -> None:
#     import httpx
#     from app.document_intelligence.local_text_recovery import (
#         check_local_llm_status,
#         recover_text_with_local_llm,
#     )
#
#     class _FakeResp:
#         def __init__(self, status_code: int, payload: dict):
#             self.status_code = status_code
#             self._payload = payload
#             self.text = str(payload)
#
#         def json(self):
#             return self._payload
#
#     class _FakeClientOnline:
#         def __init__(self, timeout=None):  # noqa: ARG002
#             pass
#
#         def __enter__(self):
#             return self
#
#         def __exit__(self, *args):
#             return False
#
#         def get(self, url: str):
#             assert url.endswith("/api/tags")
#             return _FakeResp(200, {"models": [{"name": "qwen2.5vl:3b"}]})
#
#         def post(self, url: str, json: dict):
#             assert url.endswith("/api/chat")
#             assert json["model"] == "qwen2.5vl:3b"
#             assert len(json["messages"][0]["images"]) == 1
#             return _FakeResp(
#                 200,
#                 {
#                     "message": {
#                         "content": '{"recovered_text": "Regiect location pe[r]mition", "changes": [{"original_snippet": "pe rmition", "suggested_text": "pe[r]mition", "reason": "torn seam", "confidence": "high"}]}'
#                     }
#                 },
#             )
#
#     monkeypatch.setattr(httpx, "Client", _FakeClientOnline)
#     st = check_local_llm_status(base_url="http://localhost:11434", model_name="qwen2.5vl:3b")
#     assert st.available is True
#     assert st.model_ready is True
#
#     buf = io.BytesIO()
#     Image.new("RGBA", (80, 60), (240, 240, 240, 255)).save(buf, format="PNG")
#     rec = recover_text_with_local_llm(
#         image_bytes=buf.getvalue(),
#         ocr_text="Regiect location pe rmition",
#         base_url="http://localhost:11434",
#         model_override="qwen2.5vl:3b",
#     )
#     assert rec.available is True
#     assert rec.original_pixels_modified is False
#     assert "pe[r]mition" in rec.recovered_text
#     assert len(rec.changes) == 1
#     assert rec.changes[0].suggested_text == "pe[r]mition"
#
#     # Graceful offline fallback when Ollama is unreachable
#     class _FakeClientOffline:
#         def __init__(self, timeout=None):  # noqa: ARG002
#             pass
#
#         def __enter__(self):
#             return self
#
#         def __exit__(self, *args):
#             return False
#
#         def get(self, url: str):  # noqa: ARG002
#             raise httpx.ConnectError("Connection refused")
#
#     monkeypatch.setattr(httpx, "Client", _FakeClientOffline)
#     st_off = check_local_llm_status(base_url="http://localhost:11434", model_name="qwen2.5vl:3b")
#     assert st_off.available is False
#     assert st_off.model_ready is False
#     assert "ollama pull qwen2.5vl:3b" in st_off.setup_hint
