"""Labeled multi-page clustering, ordering, front/back, and uncertainty tests (Phase 16)."""

from __future__ import annotations

from fastapi.testclient import TestClient

from app.main import app
from app.multipage import MultiPageConfig, analyze_multi_page_documents
from app.multipage.models import MultiPageFragmentInput, OcrTextLineHint


def _make_frag(
    fid: str,
    code: str,
    lab: list[float],
    ocr_text: str,
    header_line: str = "",
    footer_line: str = "",
    w: int = 240,
    h: int = 180,
    tables: int = 0,
    diag: float = 0.0,
) -> MultiPageFragmentInput:
    lines: list[OcrTextLineHint] = []
    if header_line:
        lines.append(OcrTextLineHint(text=header_line, confidence=0.9, y_ratio=0.08))
    if footer_line:
        lines.append(OcrTextLineHint(text=footer_line, confidence=0.9, y_ratio=0.92))
    return MultiPageFragmentInput(
        fragment_id=fid,
        fragment_code=code,
        width=w,
        height=h,
        area_px=float(w * h),
        lab_mean=lab,
        rgb_histogram_24=[0.2 if i < 8 else 0.05 for i in range(24)],
        texture_histogram_8=[0.3 if tables else 0.1] * 8,
        ink_coverage_ratio=0.09,
        horizontal_line_count=tables,
        vertical_line_count=tables,
        diagram_stroke_density=diag,
        ocr_text=ocr_text,
        ocr_lines=lines,
    )


def test_multipage_clustering_sequence_templates_and_front_back() -> None:
    """Verify labeled 3-page shuffled fragments cluster accurately, infer order 1->2->3, and detect front/back."""
    # Shuffled fragment order: Page 3 first, Page 1 second, Page 2 third, plus an uncertain outlier scrap
    fragments = [
        # Page 3 fragments (toned parchment + diagram + "Page 3")
        _make_frag("p3a", "F001", [195.0, 140.0, 152.0], "ACME ARCHIVE\nDiagram Appendix\nPage 3", header_line="ACME ARCHIVE", footer_line="Page 3", diag=0.18),
        _make_frag("p3b", "F002", [197.0, 139.0, 150.0], "ACME ARCHIVE\nFigure legend notes\nPage 3", header_line="ACME ARCHIVE", footer_line="Page 3", diag=0.16),
        # Page 1 fragments (bright ivory + recto wording + "Page 1")
        _make_frag("p1a", "F003", [244.0, 128.0, 128.0], "ACME ARCHIVE\nFront side Section 1\nPage 1", header_line="ACME ARCHIVE", footer_line="Page 1"),
        _make_frag("p1b", "F004", [243.0, 128.0, 129.0], "ACME ARCHIVE\nOpening contract terms\nPage 1", header_line="ACME ARCHIVE", footer_line="Page 1"),
        # Page 2 fragments (cool ledger blue-white + table lines + verso wording + "Page 2")
        _make_frag("p2a", "F005", [222.0, 124.0, 118.0], "ACME ARCHIVE\nLedger reverse back side\nPage 2", header_line="ACME ARCHIVE", footer_line="Page 2", tables=4),
        _make_frag("p2b", "F006", [220.0, 125.0, 119.0], "ACME ARCHIVE\nLedger totals row\nPage 2", header_line="ACME ARCHIVE", footer_line="Page 2", tables=4),
        # Outlier unassignable scrap (dark slate photo snippet, completely different scale/ink/tone)
        MultiPageFragmentInput(
            fragment_id="scrap",
            fragment_code="F007",
            width=45,
            height=45,
            area_px=2025.0,
            lab_mean=[42.0, 155.0, 95.0],
            rgb_histogram_24=[0.01] * 24,
            texture_histogram_8=[0.9, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.1],
            dominant_orientation_deg=45.0,
            ink_coverage_ratio=0.80,
            diagram_stroke_density=0.85,
            ocr_text="",
        ),
    ]

    result = analyze_multi_page_documents(
        fragments,
        MultiPageConfig(min_assignment_confidence=0.58, min_cluster_similarity=0.58, allow_front_back_detection=True),
    )

    assert result.diagnostics.total_fragments == 7
    assert result.diagnostics.cluster_count == 3
    assert result.diagnostics.single_page_preserved is False

    # Uncertain outlier MUST stay unassigned rather than forced
    unassigned_ids = {u.fragment_id for u in result.unassigned_fragments}
    assert "scrap" in unassigned_ids
    assert result.diagnostics.unassigned_count >= 1

    # Verify page sequence inferred as [1, 2, 3] with matching grouped fragment pairs
    hints = [c.page_number_hint for c in result.clusters]
    assert hints == [1, 2, 3]
    assert set(result.clusters[0].fragment_ids) == {"p1a", "p1b"}
    assert set(result.clusters[1].fragment_ids) == {"p2a", "p2b"}
    assert set(result.clusters[2].fragment_ids) == {"p3a", "p3b"}

    # Verify repeated header banner detected across multiple pages
    assert any(p.role == "header" and "acme archive" in p.normalized_text for p in result.detected_patterns)

    # Verify recto/verso front-back link detected between Page 1 and Page 2
    assert len(result.front_back_links) >= 1
    assert result.front_back_links[0].suggested_front_cluster_id == result.clusters[0].cluster_id
    assert result.front_back_links[0].suggested_back_cluster_id == result.clusters[1].cluster_id


def test_single_page_preservation_and_http_endpoint() -> None:
    """Verify single-page mode preserves all fragments on Page 1 and HTTP endpoint validates cleanly."""
    frags = [
        _make_frag("a1", "F001", [240.0, 128.0, 128.0], "Single sheet A"),
        _make_frag("a2", "F002", [238.0, 129.0, 128.0], "Single sheet B"),
    ]
    res = analyze_multi_page_documents(frags, MultiPageConfig(single_page_mode=True))
    assert res.diagnostics.single_page_preserved is True
    assert res.diagnostics.cluster_count == 1
    assert res.diagnostics.assigned_count == 2
    assert res.diagnostics.unassigned_count == 0

    client = TestClient(app)
    resp = client.post(
        "/api/v1/multipage/analyze",
        json={"fragments": [f.model_dump() for f in frags], "config": {"single_page_mode": False}},
    )
    assert resp.status_code == 200
    body = resp.json()
    assert body["algorithm_version"] == "1.0.0"
    assert body["diagnostics"]["total_fragments"] == 2


def test_visual_style_clustering_without_page_numbers() -> None:
    """Verify paper tint, layout style (table vs diagram vs prose), and dimensions separate clusters without OCR page hints."""
    fragments = [
        _make_frag("ivory_1", "F1", [244.0, 128.0, 128.0], "General narrative alpha"),
        _make_frag("ivory_2", "F2", [242.0, 129.0, 127.0], "General narrative beta"),
        _make_frag("ledger_1", "F3", [204.0, 120.0, 110.0], "Amount balance debit", tables=5),
        _make_frag("ledger_2", "F4", [206.0, 121.0, 111.0], "Amount balance credit", tables=5),
        _make_frag("diag_1", "F5", [176.0, 144.0, 164.0], "Schematic circuit flow", diag=0.28),
        _make_frag("diag_2", "F6", [178.0, 143.0, 162.0], "Schematic node graph", diag=0.25),
    ]
    res = analyze_multi_page_documents(
        fragments,
        MultiPageConfig(min_assignment_confidence=0.55, min_cluster_similarity=0.60, allow_front_back_detection=False),
    )
    assert res.diagnostics.cluster_count == 3
    groups = [set(c.fragment_ids) for c in res.clusters]
    assert {"ivory_1", "ivory_2"} in groups
    assert {"ledger_1", "ledger_2"} in groups
    assert {"diag_1", "diag_2"} in groups

