"""Phase 17 tests: damaged edges, content understanding, OCR evaluation, opt-in restoration & benchmark."""

from __future__ import annotations

import hashlib
import io

import numpy as np
from fastapi.testclient import TestClient
from PIL import Image, ImageDraw

from app.main import app
from app.restoration_content import (
    RestorationSettings,
    analyze_content_intelligence,
    apply_opt_in_restoration,
    detect_degraded_regions_in_image,
    evaluate_ocr_language_support,
    run_phase17_benchmark,
)
from app.storage import get_object_storage


class _MemStorage:
    def __init__(self) -> None:
        self.objects: dict[str, tuple[bytes, str]] = {}

    def put_object_bytes(self, key: str, data: bytes, content_type: str = "application/octet-stream") -> None:
        self.objects[key] = (data, content_type)

    def get_object_bytes(self, key: str) -> bytes:
        if key not in self.objects:
            raise KeyError(key)
        return self.objects[key][0]


def _make_degraded_sheet_png() -> bytes:
    """Create a synthetic document composite with stain patch, fold crease, and missing transparent gap."""
    img = Image.new("RGBA", (280, 220), (242, 238, 226, 255))
    draw = ImageDraw.Draw(img)
    # Dark text lines
    draw.rectangle([24, 34, 220, 42], fill=(28, 32, 38, 255))
    draw.rectangle([24, 62, 190, 70], fill=(34, 36, 42, 255))
    # Stain patch (strong brownish-amber shift)
    draw.ellipse([30, 95, 115, 165], fill=(176, 134, 88, 255))
    # Elongated fold crease
    draw.rectangle([150, 28, 159, 195], fill=(168, 165, 158, 255))
    # Missing interior transparent gap
    arr = np.array(img, dtype=np.uint8)
    arr[110:155, 185:235, :] = 0
    buf = io.BytesIO()
    Image.fromarray(arr).save(buf, format="PNG")
    return buf.getvalue()


def test_phase17_damaged_edge_and_structural_benchmark_improves_over_baseline() -> None:
    report = run_phase17_benchmark()
    assert report.scenarios_tested >= 4
    assert report.phase17_top1_accuracy == 1.0
    assert report.mean_score_lift > 0.0
    assert report.ocr_evaluation.active_backend
    assert len(report.ocr_evaluation.evaluated_scripts) >= 5


def test_content_intelligence_advisory_type_table_diagram_and_degraded_regions() -> None:
    orig_bytes = _make_degraded_sheet_png()
    with Image.open(io.BytesIO(orig_bytes)) as im:
        rgba = np.array(im.convert("RGBA"), dtype=np.uint8)
    rgb = rgba[:, :, :3]
    mask = np.where(rgba[:, :, 3] > 0, np.uint8(255), np.uint8(0))

    regions = detect_degraded_regions_in_image(rgb, mask, fragment_id="f1", fragment_code="F001")
    kinds = {r.kind for r in regions}
    assert "stain_discoloration" in kinds
    assert "fold_crease" in kinds

    frags = [
        {
            "fragment_id": "f1",
            "fragment_code": "F001",
            "width": 280,
            "height": 220,
            "visual": {
                "horizontal_line_count": 3,
                "vertical_line_count": 2,
                "diagram_stroke_density": 0.06,
                "ink_coverage_ratio": 0.09,
                "texture_entropy": 2.0,
                "photographic_region_ratio": 0.02,
                "gradient_orientation_hist_8": [0.25, 0.15, 0.15, 0.05, 0.25, 0.05, 0.05, 0.05],
                "line_continuity_anchors": [
                    {"orientation": "horizontal", "x1": 10, "y1": 50, "x2": 260, "y2": 50, "length_px": 250},
                    {"orientation": "horizontal", "x1": 10, "y1": 110, "x2": 260, "y2": 110, "length_px": 250},
                    {"orientation": "vertical", "x1": 80, "y1": 20, "x2": 80, "y2": 200, "length_px": 180},
                    {"orientation": "vertical", "x1": 190, "y1": 20, "x2": 190, "y2": 200, "length_px": 180},
                ],
                "content_type_hints": ["tabular"],
            },
            "ocr": {"status": "completed", "script": "latin", "box_count": 2, "mean_confidence": 0.86},
        }
    ]
    res = analyze_content_intelligence(frags, images_with_masks=[("f1", "F001", rgb, mask)])
    assert res.document_type_suggestion.is_advisory_only is True
    assert res.document_type_suggestion.hard_dependency is False
    assert res.document_type_suggestion.suggested_type in ("tabular_ledger", "mixed_document")
    assert res.table_structure.has_table_structure is True
    assert res.review_recommended is True
    assert len(res.degraded_regions) >= 2


def test_opt_in_restoration_requires_consent_preserves_original_and_outputs_mask() -> None:
    orig_bytes = _make_degraded_sheet_png()
    orig_sha = hashlib.sha256(orig_bytes).hexdigest()

    # Without explicit consent, must raise ValueError
    try:
        apply_opt_in_restoration(
            orig_bytes,
            "v1",
            RestorationSettings(enable_restoration=True, explicit_user_consent=False),
        )
        assert False, "Expected ValueError when explicit_user_consent=False"
    except ValueError:
        pass

    bundle = apply_opt_in_restoration(
        orig_bytes,
        "v1",
        RestorationSettings(enable_restoration=True, explicit_user_consent=True),
    )
    assert bundle.report.preserved_original_unmodified is True
    assert bundle.report.explicit_consent_recorded is True
    assert bundle.report.source_original_sha256 == orig_sha
    assert bundle.report.restored_sha256 != orig_sha
    assert bundle.report.generated_pixel_count > 0
    assert len(bundle.report.generated_regions) >= 2

    # Verify mask PNG marks non-zero alpha strictly over generated/modified pixels
    with Image.open(io.BytesIO(bundle.mask_png_bytes)) as mim:
        mask_arr = np.array(mim.convert("RGBA"), dtype=np.uint8)
    assert int(np.count_nonzero(mask_arr[:, :, 3])) > 0


def test_ocr_evaluation_and_phase17_http_endpoints() -> None:
    storage = _MemStorage()
    orig_bytes = _make_degraded_sheet_png()
    storage.put_object_bytes("orig/v1.png", orig_bytes, "image/png")
    app.dependency_overrides[get_object_storage] = lambda: storage

    try:
        client = TestClient(app)
        eval_resp = client.get("/api/v1/restoration/ocr-evaluation")
        assert eval_resp.status_code == 200
        eval_data = eval_resp.json()
        assert any(r["script_id"] == "latin" for r in eval_data["evaluated_scripts"])
        assert evaluate_ocr_language_support().active_backend == eval_data["active_backend"]

        bench_resp = client.get("/api/v1/restoration/benchmark")
        assert bench_resp.status_code == 200
        assert bench_resp.json()["phase17_top1_accuracy"] == 1.0

        # Consent guard check over HTTP
        bad_resp = client.post(
            "/api/v1/restoration/apply",
            json={
                "project_id": "p1",
                "page_id": "pg1",
                "source_version_id": "v1",
                "target_version_id": "v2",
                "original_output_storage_key": "orig/v1.png",
                "settings": {"enable_restoration": True, "explicit_user_consent": False},
            },
        )
        assert bad_resp.status_code == 400

        ok_resp = client.post(
            "/api/v1/restoration/apply",
            json={
                "project_id": "p1",
                "page_id": "pg1",
                "source_version_id": "v1",
                "target_version_id": "v2",
                "original_output_storage_key": "orig/v1.png",
                "settings": {"enable_restoration": True, "explicit_user_consent": True},
            },
        )
        assert ok_resp.status_code == 200
        ok_data = ok_resp.json()
        assert ok_data["restoration_output_storage_key"] in storage.objects
        assert ok_data["restoration_mask_storage_key"] in storage.objects
        assert ok_data["report"]["preserved_original_unmodified"] is True
        assert hashlib.sha256(storage.get_object_bytes("orig/v1.png")).hexdigest() == ok_data["report"]["source_original_sha256"]
    finally:
        app.dependency_overrides.clear()
