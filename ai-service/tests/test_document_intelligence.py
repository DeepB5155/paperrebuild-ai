"""Phase 19 tests: page-coordinate OCR, structured tables, categorization, searchable PDF & cited Q&A."""

from __future__ import annotations

import hashlib
import io
import re
import zlib

from fastapi.testclient import TestClient
from PIL import Image

from app.document_intelligence import (
    PositionedFragmentOcrInput,
    answer_grounded_question,
    build_searchable_pdf_bytes,
    extract_page_intelligence,
    search_project_regions,
)
from app.main import app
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


def _make_sample_page_png() -> bytes:
    img = Image.new("RGBA", (600, 400), (245, 240, 230, 255))
    buf = io.BytesIO()
    img.save(buf, format="PNG")
    return buf.getvalue()


def test_extract_tables_categorization_corrections_and_search_qa() -> None:
    fragments = [
        PositionedFragmentOcrInput(
            fragment_id="frag-1",
            fragment_code="F001",
            pose_x=40.0,
            pose_y=30.0,
            pose_rotation_deg=0.0,
            width=500,
            height=200,
            horizontal_line_count=2,
            vertical_line_count=2,
            ocr_boxes=[
                {"text": "Invoice Item", "confidence": 0.94, "boxPolygon": [[10, 10], [160, 10], [160, 34], [10, 34]]},
                {"text": "Total USD", "confidence": 0.92, "boxPolygon": [[280, 10], [420, 10], [420, 34], [280, 34]]},
                {"text": "Paper Rebuild Kit", "confidence": 0.89, "boxPolygon": [[10, 60], [200, 60], [200, 84], [10, 84]]},
                {"text": "$420.00", "confidence": 0.88, "boxPolygon": [[280, 60], [380, 60], [380, 84], [280, 84]]},
            ],
        )
    ]

    intel = extract_page_intelligence(
        page_id="pg1",
        page_number=1,
        fragments=fragments,
        prior_corrections={"f001-b4": ("$425.00", "Verified against scanned receipt")},
    )
    assert intel.categorization.is_advisory_only is True
    assert intel.categorization.category == "invoice_financial"
    assert len(intel.extracted_tables) == 1
    assert intel.extracted_tables[0].row_count == 2
    assert intel.extracted_tables[0].col_count == 2
    assert "$425.00" in intel.extracted_tables[0].csv_preview

    corrected = next(r for r in intel.text_regions if r.region_id == "f001-b4")
    assert corrected.ocr_text == "$420.00"
    assert corrected.display_text == "$425.00"
    assert corrected.is_user_corrected is True
    assert corrected.page_x == 320.0  # 40 + 280

    # Full-text search points to exact page & region
    search_res = search_project_regions("proj-1", "$425.00", intel.text_regions)
    assert search_res.total_hits == 1
    assert search_res.hits[0].page_number == 1
    assert search_res.hits[0].region_id == "f001-b4"
    assert search_res.hits[0].is_user_corrected is True

    # Grounded Q&A cites exact source page, fragment & region
    qa = answer_grounded_question("proj-1", "What is the total USD amount?", intel.text_regions, intel.extracted_tables)
    assert qa.grounded is True
    assert qa.no_ungrounded_generation is True
    assert len(qa.citations) >= 1
    assert any(c.region_id == "f001-b4" and c.page_number == 1 for c in qa.citations)
    assert "[Page 1, F001/" in qa.answer

    # Unanswerable query returns honest non-fabricated response
    no_qa = answer_grounded_question("proj-1", "What is the orbital velocity of Mars?", intel.text_regions)
    assert len(no_qa.citations) == 0
    assert "No grounded match" in no_qa.answer


def test_searchable_pdf_embeds_original_image_and_invisible_text_layer() -> None:
    png = _make_sample_page_png()
    orig_sha = hashlib.sha256(png).hexdigest()
    intel = extract_page_intelligence(
        page_id="pg1",
        page_number=1,
        fragments=[
            PositionedFragmentOcrInput(
                fragment_id="f1",
                fragment_code="F001",
                pose_x=20.0,
                pose_y=20.0,
                width=300,
                height=120,
                ocr_boxes=[{"text": "Searchable Archival Token", "confidence": 0.95, "boxPolygon": [[0, 0], [220, 0], [220, 28], [0, 28]]}],
            )
        ],
    )
    pdf_bytes, region_cnt = build_searchable_pdf_bytes([(png, intel.text_regions)], dpi=150)
    assert pdf_bytes.startswith(b"%PDF-1.4")
    assert region_cnt == 1
    # Source bytes remain unchanged
    assert hashlib.sha256(png).hexdigest() == orig_sha

    # Decompress streams inside PDF and confirm invisible (`3 Tr`) text layer contains our token
    decompressed_streams: list[bytes] = []
    for match in re.finditer(b"stream\n(.*?)\nendstream", pdf_bytes, flags=re.DOTALL):
        try:
            decompressed_streams.append(zlib.decompress(match.group(1)))
        except Exception:
            pass
    joined = b"\n".join(decompressed_streams)
    assert b"3 Tr" in joined
    assert b"Searchable Archival Token" in joined


def test_document_intelligence_http_endpoints() -> None:
    storage = _MemStorage()
    png = _make_sample_page_png()
    storage.put_object_bytes("pages/pg1.png", png, "image/png")
    app.dependency_overrides[get_object_storage] = lambda: storage

    try:
        client = TestClient(app)
        ext = client.post(
            "/api/v1/intelligence/extract-page",
            json={
                "page_id": "pg1",
                "page_number": 1,
                "fragments": [
                    {
                        "fragment_id": "f1",
                        "fragment_code": "F001",
                        "pose_x": 10.0,
                        "pose_y": 15.0,
                        "width": 200,
                        "height": 80,
                        "ocr_boxes": [
                            {"text": "Confidential Contract", "confidence": 0.91, "boxPolygon": [[0, 0], [180, 0], [180, 24], [0, 24]]}
                        ],
                    }
                ],
            },
        )
        assert ext.status_code == 200
        ext_data = ext.json()
        assert ext_data["categorization"]["category"] == "contract_legal"

        s_resp = client.post(
            "/api/v1/intelligence/search",
            json={"project_id": "p1", "query": "Contract", "regions": ext_data["text_regions"]},
        )
        assert s_resp.status_code == 200
        assert s_resp.json()["total_hits"] == 1

        qa_resp = client.post(
            "/api/v1/intelligence/qa",
            json={
                "project_id": "p1",
                "question": "Summarize the contract document",
                "regions": ext_data["text_regions"],
                "tables": ext_data["extracted_tables"],
            },
        )
        assert qa_resp.status_code == 200
        assert len(qa_resp.json()["citations"]) == 1

        pdf_resp = client.post(
            "/api/v1/intelligence/searchable-pdf",
            json={
                "project_id": "p1",
                "export_id": "exp1",
                "pages": [
                    {
                        "page_id": "pg1",
                        "page_number": 1,
                        "version_id": "v1",
                        "image_storage_key": "pages/pg1.png",
                        "text_regions": ext_data["text_regions"],
                    }
                ],
            },
        )
        assert pdf_resp.status_code == 200
        pdf_meta = pdf_resp.json()
        assert pdf_meta["original_image_layer_preserved"] is True
        assert pdf_meta["output_storage_key"] in storage.objects
    finally:
        app.dependency_overrides.clear()
