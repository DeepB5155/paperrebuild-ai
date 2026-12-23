"""Page-coordinate OCR projection, structured table extraction, and document categorization."""

from __future__ import annotations

import math
import time
from typing import Any

from app.document_intelligence.models import (
    PHASE19_VERSION,
    DocumentCategorizationSuggestion,
    ExtractedTableCell,
    ExtractedTableRecord,
    PageDocumentIntelligencePayload,
    PageOcrTextRegion,
    PositionedFragmentOcrInput,
)

_CATEGORY_KEYWORDS: dict[str, tuple[str, ...]] = {
    "invoice_financial": ("invoice", "total", "subtotal", "amount", "tax", "balance", "payment", "usd", "$"),
    "contract_legal": ("agreement", "contract", "party", "clause", "hereby", "witness", "terms", "liability"),
    "technical_report": ("figure", "diagram", "section", "appendix", "abstract", "specification", "table"),
    "correspondence_memo": ("dear", "sincerely", "memo", "subject", "from", "to", "date", "regards"),
    "ledger_table": ("ledger", "debit", "credit", "account", "qty", "rate", "row", "column"),
}


def _transform_local_box_to_page(
    box_polygon: list[list[float]] | None,
    fallback_w: int,
    fallback_h: int,
    pose_x: float,
    pose_y: float,
    pose_rot_deg: float,
    pose_scale: float,
) -> tuple[float, float, float, float]:
    """Map fragment-local OCR polygon onto reconstructed page bounding coordinates."""
    pts = (
        box_polygon
        if box_polygon and len(box_polygon) >= 2
        else [[0.0, 0.0], [float(max(1, fallback_w)), 0.0], [float(max(1, fallback_w)), float(max(1, fallback_h))], [0.0, float(max(1, fallback_h))]]
    )
    rad = math.radians(pose_rot_deg)
    cos_a = math.cos(rad)
    sin_a = math.sin(rad)

    xs: list[float] = []
    ys: list[float] = []
    for pt in pts:
        lx = float(pt[0]) * pose_scale
        ly = float(pt[1]) * pose_scale
        wx = pose_x + cos_a * lx - sin_a * ly
        wy = pose_y + sin_a * lx + cos_a * ly
        xs.append(wx)
        ys.append(wy)

    min_x, max_x = min(xs), max(xs)
    min_y, max_y = min(ys), max(ys)
    return (
        round(min_x, 2),
        round(min_y, 2),
        round(max(8.0, max_x - min_x), 2),
        round(max(8.0, max_y - min_y), 2),
    )


def _cluster_1d(vals: list[float], tol: float = 18.0) -> list[float]:
    if not vals:
        return []
    s = sorted(vals)
    groups: list[list[float]] = [[s[0]]]
    for v in s[1:]:
        if abs(v - groups[-1][-1]) <= tol:
            groups[-1].append(v)
        else:
            groups.append([v])
    return [sum(g) / len(g) for g in groups]


def extract_tables_from_regions(
    page_id: str,
    page_number: int,
    fragments: list[PositionedFragmentOcrInput],
    regions: list[PageOcrTextRegion],
) -> list[ExtractedTableRecord]:
    """Group coordinate-aligned OCR regions & structural line grids into structured tables."""
    total_h_lines = sum(f.horizontal_line_count for f in fragments)
    total_v_lines = sum(f.vertical_line_count for f in fragments)
    has_grid_evidence = (total_h_lines >= 1 and total_v_lines >= 1) or (total_h_lines + total_v_lines >= 3)

    non_empty = [r for r in regions if r.display_text.strip()]
    if len(non_empty) < 2 and not has_grid_evidence:
        return []

    # Cluster region Y-centers into table rows and X-centers into columns
    y_centers = [r.page_y + 0.5 * r.page_height for r in non_empty]
    x_centers = [r.page_x + 0.5 * r.page_width for r in non_empty]
    row_bands = _cluster_1d(y_centers, tol=20.0)
    col_bands = _cluster_1d(x_centers, tol=42.0)

    # Require multi-column grid evidence or >= 2x2 aligned structure to emit a table
    if not has_grid_evidence and (len(row_bands) < 2 or len(col_bands) < 2):
        return []
    if not non_empty:
        return []

    cells: list[ExtractedTableCell] = []
    grid: dict[tuple[int, int], list[str]] = {}
    used_frags: set[str] = set()

    for reg in non_empty:
        ry = reg.page_y + 0.5 * reg.page_height
        rx = reg.page_x + 0.5 * reg.page_width
        r_idx = min(range(len(row_bands)), key=lambda i: abs(row_bands[i] - ry))
        c_idx = min(range(len(col_bands)), key=lambda i: abs(col_bands[i] - rx))
        grid.setdefault((r_idx, c_idx), []).append(reg.display_text.strip())
        used_frags.add(reg.fragment_id)
        cells.append(
            ExtractedTableCell(
                row_index=r_idx,
                col_index=c_idx,
                text=reg.display_text.strip(),
                confidence=reg.confidence,
                page_x=reg.page_x,
                page_y=reg.page_y,
                page_width=reg.page_width,
                page_height=reg.page_height,
                source_fragment_id=reg.fragment_id,
                source_fragment_code=reg.fragment_code,
            )
        )

    n_rows = max(len(row_bands), 1)
    n_cols = max(len(col_bands), 1)
    csv_lines: list[str] = []
    for ri in range(n_rows):
        row_vals = [" ".join(grid.get((ri, ci), [])).replace('"', '""') for ci in range(n_cols)]
        csv_lines.append(",".join(f'"{v}"' if ("," in v or '"' in v) else v for v in row_vals))

    bx0 = min(c.page_x for c in cells)
    by0 = min(c.page_y for c in cells)
    bx1 = max(c.page_x + c.page_width for c in cells)
    by1 = max(c.page_y + c.page_height for c in cells)
    mean_conf = round(sum(c.confidence for c in cells) / max(len(cells), 1), 3)

    return [
        ExtractedTableRecord(
            table_id=f"tbl-{page_number}-1",
            page_id=page_id,
            page_number=page_number,
            row_count=n_rows,
            col_count=n_cols,
            confidence=min(0.96, round(0.55 * mean_conf + (0.40 if has_grid_evidence else 0.25), 3)),
            page_x=round(bx0, 2),
            page_y=round(by0, 2),
            page_width=round(max(1.0, bx1 - bx0), 2),
            page_height=round(max(1.0, by1 - by0), 2),
            cells=cells,
            csv_preview="\n".join(csv_lines),
            provenance_fragment_ids=sorted(used_frags),
        )
    ]


def suggest_document_category(
    regions: list[PageOcrTextRegion],
    tables: list[ExtractedTableRecord],
    fragments: list[PositionedFragmentOcrInput],
) -> DocumentCategorizationSuggestion:
    """Infer advisory document category from indexed text and structural clues."""
    combined_lower = " ".join(r.display_text.lower() for r in regions if r.display_text)
    scores: dict[str, float] = {}
    matched: dict[str, list[str]] = {}

    for cat, kws in _CATEGORY_KEYWORDS.items():
        hits = [kw for kw in kws if kw in combined_lower]
        matched[cat] = hits
        scores[cat] = float(len(hits))

    if tables:
        scores["ledger_table"] = scores.get("ledger_table", 0.0) + 1.5
    if any(f.diagram_stroke_density >= 0.045 for f in fragments):
        scores["diagram_schematic"] = scores.get("diagram_schematic", 0.0) + 1.8

    best_cat, best_score = max(scores.items(), key=lambda kv: kv[1])
    if best_score <= 0.4:
        return DocumentCategorizationSuggestion(
            category="archival_general",
            confidence=0.4,
            is_advisory_only=True,
            keywords_matched=[],
            explanation="No strong domain keywords or table/diagram markers; categorized as archival_general (advisory).",
        )

    total = max(sum(scores.values()), 1e-6)
    conf = round(min(0.95, 0.45 + 0.50 * (best_score / total)), 3)
    kws_out = matched.get(best_cat, [])
    return DocumentCategorizationSuggestion(
        category=best_cat,  # type: ignore[arg-type]
        confidence=conf,
        is_advisory_only=True,
        keywords_matched=kws_out,
        explanation=f"Advisory match for '{best_cat}' based on {len(kws_out)} keywords and layout signals.",
    )


def extract_page_intelligence(
    page_id: str,
    page_number: int,
    fragments: list[PositionedFragmentOcrInput],
    prior_corrections: dict[str, tuple[str, str | None]] | None = None,
) -> PageDocumentIntelligencePayload:
    """Build searchable page-coordinate OCR regions, structured tables, and category suggestion."""
    t0 = time.perf_counter()
    corr_map = prior_corrections or {}
    regions: list[PageOcrTextRegion] = []

    for frag in sorted(fragments, key=lambda f: f.fragment_code):
        if frag.ocr_boxes:
            for b_idx, box in enumerate(frag.ocr_boxes, start=1):
                raw_text = str(box.get("text") or "").strip()
                if not raw_text:
                    continue
                conf = float(box.get("confidence") or 0.75)
                rid = f"{frag.fragment_code.lower()}-b{b_idx}"
                px, py, pw, ph = _transform_local_box_to_page(
                    box.get("boxPolygon") or box.get("box_polygon"),
                    frag.width,
                    frag.height,
                    frag.pose_x,
                    frag.pose_y,
                    frag.pose_rotation_deg,
                    frag.pose_scale,
                )
                corr = corr_map.get(rid)
                regions.append(
                    PageOcrTextRegion(
                        region_id=rid,
                        fragment_id=frag.fragment_id,
                        fragment_code=frag.fragment_code,
                        page_id=page_id,
                        page_number=page_number,
                        ocr_text=raw_text,
                        display_text=corr[0] if corr else raw_text,
                        confidence=round(min(1.0, max(0.0, conf)), 3),
                        page_x=px,
                        page_y=py,
                        page_width=pw,
                        page_height=ph,
                        is_user_corrected=bool(corr),
                        correction_note=corr[1] if corr else None,
                    )
                )
        elif frag.ocr_text.strip():
            # Fragment-level fallback if OCR boxes were omitted
            raw_text = frag.ocr_text.strip()
            rid = f"{frag.fragment_code.lower()}-b1"
            px, py, pw, ph = _transform_local_box_to_page(
                None,
                frag.width,
                frag.height,
                frag.pose_x,
                frag.pose_y,
                frag.pose_rotation_deg,
                frag.pose_scale,
            )
            corr = corr_map.get(rid)
            regions.append(
                PageOcrTextRegion(
                    region_id=rid,
                    fragment_id=frag.fragment_id,
                    fragment_code=frag.fragment_code,
                    page_id=page_id,
                    page_number=page_number,
                    ocr_text=raw_text,
                    display_text=corr[0] if corr else raw_text,
                    confidence=0.72,
                    page_x=px,
                    page_y=py,
                    page_width=pw,
                    page_height=ph,
                    is_user_corrected=bool(corr),
                    correction_note=corr[1] if corr else None,
                )
            )

    # Sort reading order top-to-bottom, left-to-right on the reconstructed page
    regions.sort(key=lambda r: (round(r.page_y / 18.0), r.page_x, r.region_id))

    tables = extract_tables_from_regions(page_id, page_number, fragments, regions)
    cat = suggest_document_category(regions, tables, fragments)
    full_text = "\n".join(r.display_text for r in regions if r.display_text.strip())

    return PageDocumentIntelligencePayload(
        algorithm_version=PHASE19_VERSION,
        page_id=page_id,
        page_number=page_number,
        text_regions=regions,
        extracted_tables=tables,
        categorization=cat,
        full_page_text=full_text,
        processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
    )
