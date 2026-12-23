"""Project-scoped full-text search and strictly source-cited extractive Q&A."""

from __future__ import annotations

import re
import time

from app.document_intelligence.models import (
    PHASE19_VERSION,
    DocumentQaResult,
    ExtractedTableRecord,
    GroundedCitation,
    PageOcrTextRegion,
    ProjectSearchResult,
    SearchHitItem,
)

_STOPWORDS = {
    "a", "an", "and", "are", "as", "at", "be", "by", "did", "do", "does", "for",
    "from", "how", "in", "is", "it", "of", "on", "or", "that", "the", "this",
    "to", "was", "what", "when", "where", "which", "who", "why", "with", "summarize", "summary",
}


def _tokenize(text: str) -> list[str]:
    return [t for t in re.findall(r"[a-z0-9$%./-]+", text.lower()) if len(t) >= 2]


def search_project_regions(
    project_id: str,
    query: str,
    regions: list[PageOcrTextRegion],
    *,
    limit: int = 25,
) -> ProjectSearchResult:
    """Rank indexed OCR & user-corrected text regions pointing to exact pages and coordinates."""
    t0 = time.perf_counter()
    clean_q = query.strip()
    if not clean_q:
        return ProjectSearchResult(
            algorithm_version=PHASE19_VERSION,
            project_id=project_id,
            query=query,
            total_hits=0,
            hits=[],
            processing_ms=0.0,
        )

    q_lower = clean_q.lower()
    q_tokens = _tokenize(clean_q) or [q_lower]

    scored_hits: list[SearchHitItem] = []
    for idx, reg in enumerate(regions):
        txt = (reg.display_text or "").strip()
        if not txt:
            continue
        t_lower = txt.lower()
        t_tokens = set(_tokenize(txt))

        phrase_match = q_lower in t_lower
        token_hits = sum(1 for tok in q_tokens if tok in t_lower or tok in t_tokens)
        if not phrase_match and token_hits == 0:
            continue

        coverage = token_hits / max(len(q_tokens), 1)
        score = min(1.0, (0.55 if phrase_match else 0.0) + 0.45 * coverage)
        if score <= 0.0:
            continue

        scored_hits.append(
            SearchHitItem(
                hit_id=f"hit-{reg.page_number}-{reg.region_id}-{idx}",
                project_id=project_id,
                page_id=reg.page_id,
                page_number=reg.page_number,
                region_id=reg.region_id,
                fragment_id=reg.fragment_id,
                fragment_code=reg.fragment_code,
                snippet=txt[:180],
                matched_text=txt,
                is_user_corrected=reg.is_user_corrected,
                source_layer=reg.source_layer,
                page_x=reg.page_x,
                page_y=reg.page_y,
                page_width=reg.page_width,
                page_height=reg.page_height,
                score=round(score, 4),
            )
        )

    scored_hits.sort(key=lambda h: (-h.score, h.page_number, h.page_y, h.page_x))
    clipped = scored_hits[: max(1, limit)]
    return ProjectSearchResult(
        algorithm_version=PHASE19_VERSION,
        project_id=project_id,
        query=clean_q,
        total_hits=len(scored_hits),
        hits=clipped,
        processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
    )


def answer_grounded_question(
    project_id: str,
    question: str,
    regions: list[PageOcrTextRegion],
    tables: list[ExtractedTableRecord] | None = None,
) -> DocumentQaResult:
    """Produce a grounded extractive answer or summary citing exact pages, fragments, and boxes."""
    t0 = time.perf_counter()
    clean_q = question.strip()
    is_summary = any(w in clean_q.lower() for w in ("summarize", "summary", "overview"))
    q_terms = [t for t in _tokenize(clean_q) if t not in _STOPWORDS]

    ranked_map: dict[tuple[str, str], tuple[float, PageOcrTextRegion]] = {}
    for reg in regions:
        txt = (reg.display_text or "").strip()
        if not txt:
            continue
        t_lower = txt.lower()
        key = (reg.page_id, reg.region_id)
        if is_summary or not q_terms:
            score = 0.5 + 0.5 * reg.confidence
            ranked_map[key] = (score, reg)
        else:
            hits = sum(1 for term in q_terms if term in t_lower)
            if hits > 0:
                score = (hits / len(q_terms)) * 0.75 + 0.25 * reg.confidence
                ranked_map[key] = (score, reg)

    if tables and not is_summary and q_terms:
        region_by_coord: dict[tuple[str, str, float, float], PageOcrTextRegion] = {
            (r.page_id, r.fragment_id, round(r.page_x, 1), round(r.page_y, 1)): r
            for r in regions
        }
        for table in tables:
            cell_regions: dict[tuple[int, int], PageOcrTextRegion] = {}
            matched_coords: list[tuple[int, int, float]] = []
            for cell in table.cells:
                reg = region_by_coord.get(
                    (table.page_id, cell.source_fragment_id, round(cell.page_x, 1), round(cell.page_y, 1))
                )
                if reg is None:
                    continue
                cell_regions[(cell.row_index, cell.col_index)] = reg
                existing = ranked_map.get((reg.page_id, reg.region_id))
                if existing is not None:
                    matched_coords.append((cell.row_index, cell.col_index, existing[0]))

            for m_row, m_col, m_score in matched_coords:
                prop_score = round(m_score * 0.72, 4)
                for (r_idx, c_idx), sib_reg in cell_regions.items():
                    if (r_idx == m_row and c_idx != m_col) or (c_idx == m_col and r_idx != m_row):
                        sib_key = (sib_reg.page_id, sib_reg.region_id)
                        cur = ranked_map.get(sib_key)
                        if cur is None or prop_score > cur[0]:
                            ranked_map[sib_key] = (prop_score, sib_reg)

    ranked = list(ranked_map.values())
    ranked.sort(key=lambda pair: (-pair[0], pair[1].page_number, pair[1].page_y, pair[1].page_x))
    top_pairs = ranked[:6]

    if not top_pairs:
        return DocumentQaResult(
            algorithm_version=PHASE19_VERSION,
            project_id=project_id,
            question=clean_q,
            answer=(
                "No grounded match found in indexed OCR or user-corrected text for this question. "
                "Original pixels remain preserved; verify OCR transcription or index additional pages."
            ),
            summary_lines=[],
            grounded=True,
            citations=[],
            processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
        )

    citations: list[GroundedCitation] = []
    summary_lines: list[str] = []
    answer_clauses: list[str] = []

    for idx, (_, reg) in enumerate(top_pairs, start=1):
        cit_tag = f"[Page {reg.page_number}, {reg.fragment_code}/{reg.region_id}]"
        txt = reg.display_text.strip()
        citations.append(
            GroundedCitation(
                citation_id=f"cit-{idx}",
                page_id=reg.page_id,
                page_number=reg.page_number,
                region_id=reg.region_id,
                fragment_id=reg.fragment_id,
                fragment_code=reg.fragment_code,
                quoted_text=txt,
                page_x=reg.page_x,
                page_y=reg.page_y,
                page_width=reg.page_width,
                page_height=reg.page_height,
                confidence=reg.confidence,
                is_user_corrected=reg.is_user_corrected,
            )
        )
        summary_lines.append(f"{txt} {cit_tag}")
        if idx <= 3:
            answer_clauses.append(f'"{txt}" {cit_tag}')

    if tables and is_summary:
        answer_prefix = (
            f"Summary grounded across {len(citations)} indexed regions and {len(tables)} extracted table(s): "
        )
    elif is_summary:
        answer_prefix = f"Summary grounded across {len(citations)} indexed regions: "
    else:
        answer_prefix = "Grounded evidence found: "

    answer_text = answer_prefix + "; ".join(answer_clauses) + "."

    return DocumentQaResult(
        algorithm_version=PHASE19_VERSION,
        project_id=project_id,
        question=clean_q,
        answer=answer_text,
        summary_lines=summary_lines,
        grounded=True,
        no_ungrounded_generation=True,
        citations=citations,
        processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
    )
