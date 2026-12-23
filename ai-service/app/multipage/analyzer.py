"""Multi-page clustering, header/footer template detection, ordering, and front/back analysis."""

from __future__ import annotations

from collections import Counter
import math
import re
import time

import numpy as np

from app.multipage.models import (
    MULTIPAGE_VERSION,
    AssignmentClue,
    DetectedHeaderFooterPattern,
    FragmentPageAssignment,
    FrontBackLinkSuggestion,
    MultiPageConfig,
    MultiPageDiagnostics,
    MultiPageFragmentInput,
    MultiPageIntelligenceResult,
    SuggestedPageCluster,
)

_PAGE_NUM_RE = re.compile(
    r"(?:\bpage\s*(\d{1,3})\b|\bp\.?\s*(\d{1,3})\b|(?:^|\s)[-\u2013]\s*(\d{1,3})\s*[-\u2013](?:\s|$)|\b(\d{1,3})\s*/\s*(\d{1,3})\b)",
    re.IGNORECASE,
)
_CONTINUATION_RE = re.compile(r"\b(?:continued(?:\s+from)?(?:\s+p(?:age)?\.?)?\s*(\d{1,3})?|cont\.?|appendix|conclusion|summary)\b", re.IGNORECASE)
_FRONT_BACK_RE = re.compile(r"\b(?:verso|recto|reverse|back\s+side|front\s+side|side\s*([ab12]))\b", re.IGNORECASE)
_STOPWORDS = {"the", "and", "for", "with", "that", "this", "from", "into", "page", "section"}


def _cosine(a: list[float], b: list[float]) -> float | None:
    if not a or not b or len(a) != len(b):
        return None
    va = np.asarray(a, dtype=np.float64)
    vb = np.asarray(b, dtype=np.float64)
    na = float(np.linalg.norm(va))
    nb = float(np.linalg.norm(vb))
    if na < 1e-8 or nb < 1e-8:
        return None
    return float(min(1.0, max(0.0, float(np.dot(va, vb)) / (na * nb))))


def _normalize_text(text: str) -> str:
    return re.sub(r"\s+", " ", text.strip().lower())


def _extract_tokens(text: str) -> set[str]:
    words = re.findall(r"[a-z0-9]{3,}", text.lower())
    return {w for w in words if w not in _STOPWORDS and not w.isdigit()}


def _extract_page_hint(text: str) -> int | None:
    m = _PAGE_NUM_RE.search(text)
    if not m:
        return None
    for grp in m.groups():
        if grp and grp.isdigit():
            val = int(grp)
            if 1 <= val <= 500:
                return val
    return None


def _extract_header_footer_candidates(frag: MultiPageFragmentInput) -> tuple[str | None, str | None]:
    header: str | None = None
    footer: str | None = None
    if frag.ocr_lines:
        top_lines = [ln.text.strip() for ln in frag.ocr_lines if ln.y_ratio <= 0.24 and len(ln.text.strip()) >= 3]
        bot_lines = [ln.text.strip() for ln in frag.ocr_lines if ln.y_ratio >= 0.76 and len(ln.text.strip()) >= 3]
        if top_lines:
            header = _normalize_text(top_lines[0])
        if bot_lines:
            footer = _normalize_text(bot_lines[-1])
    elif frag.ocr_text.strip():
        raw_lines = [ln.strip() for ln in frag.ocr_text.splitlines() if len(ln.strip()) >= 3]
        if len(raw_lines) >= 2:
            header = _normalize_text(raw_lines[0])
            footer = _normalize_text(raw_lines[-1])
        elif len(raw_lines) == 1 and _extract_page_hint(raw_lines[0]) is not None:
            footer = _normalize_text(raw_lines[0])
    return header, footer


def _template_sig(frag: MultiPageFragmentInput) -> str:
    has_table = frag.horizontal_line_count >= 2 and frag.vertical_line_count >= 2
    has_diagram = frag.diagram_stroke_density >= 0.08
    has_text = bool(frag.ocr_text.strip()) or frag.ink_coverage_ratio >= 0.03
    parts = [
        "table" if has_table else "no_table",
        "diagram" if has_diagram else "no_diagram",
        "text" if has_text else "sparse",
    ]
    return "+".join(parts)


def _pairwise_affinity(
    a: MultiPageFragmentInput,
    b: MultiPageFragmentInput,
    hf_a: tuple[str | None, str | None],
    hf_b: tuple[str | None, str | None],
) -> tuple[float, list[AssignmentClue]]:
    """Compute explainable affinity [0..1] across paper color, style, dimensions, typography, content, and templates."""
    clues: list[AssignmentClue] = []
    signals: list[tuple[float, float]] = []

    # 1. Paper tint & color (Lab distance sensitive to stained vs ivory vs tinted sheets)
    lab_sim = 0.5
    if len(a.lab_mean) >= 3 and len(b.lab_mean) >= 3:
        dist = math.sqrt(sum((float(a.lab_mean[i]) - float(b.lab_mean[i])) ** 2 for i in range(3)))
        lab_sim = math.exp(-dist / 18.0)
    rgb_cos = _cosine(a.rgb_histogram_24, b.rgb_histogram_24)
    color_sim = (0.75 * lab_sim + 0.25 * rgb_cos) if rgb_cos is not None else lab_sim
    signals.append((0.36, color_sim))
    clues.append(AssignmentClue(kind="paper_color", weight=0.36, summary=f"Paper Lab/RGB color similarity {color_sim:.2f}"))

    # 2. Visual texture & layout style (texture hist + diagram density + table line structure)
    tex_cos = _cosine(a.texture_histogram_8, b.texture_histogram_8)
    diag_sim = 1.0 - min(1.0, abs(a.diagram_stroke_density - b.diagram_stroke_density) * 4.0)
    tbl_a = int(a.horizontal_line_count > 0 or a.vertical_line_count > 0)
    tbl_b = int(b.horizontal_line_count > 0 or b.vertical_line_count > 0)
    tbl_match = 1.0 if tbl_a == tbl_b else 0.15
    style_sim = (0.45 * tex_cos + 0.28 * diag_sim + 0.27 * tbl_match) if tex_cos is not None else (0.50 * diag_sim + 0.50 * tbl_match)
    signals.append((0.28, style_sim))
    clues.append(AssignmentClue(kind="visual_style", weight=0.28, summary=f"Texture/layout style match {style_sim:.2f}"))

    # 3. Dimensions / fragment scale compatibility
    ar_a = a.width / max(float(a.height), 1.0)
    ar_b = b.width / max(float(b.height), 1.0)
    area_ratio = min(a.area_px, b.area_px) / max(a.area_px, b.area_px, 1.0)
    ar_sim = min(ar_a, ar_b) / max(ar_a, ar_b, 1e-6)
    dim_sim = 0.5 * area_ratio + 0.5 * ar_sim
    signals.append((0.10, dim_sim))
    clues.append(AssignmentClue(kind="dimensions", weight=0.10, summary=f"Scale/aspect compatibility {dim_sim:.2f}"))

    # 4. Typography & orientation consistency
    orient_diff = abs(((a.dominant_orientation_deg - b.dominant_orientation_deg + 90.0) % 180.0) - 90.0)
    orient_sim = math.exp(-((orient_diff / 20.0) ** 2))
    ink_sim = 1.0 - min(1.0, abs(a.ink_coverage_ratio - b.ink_coverage_ratio) * 3.0)
    typo_sim = 0.65 * orient_sim + 0.35 * ink_sim
    signals.append((0.12, typo_sim))
    clues.append(AssignmentClue(kind="typography", weight=0.12, summary=f"Typography/ink & orientation match {typo_sim:.2f}"))

    # 5. Content & header/footer continuity; distinct page numbers act as a strong cannot-link separator!
    pa, pb = _extract_page_hint(a.ocr_text), _extract_page_hint(b.ocr_text)
    if pa is not None and pb is not None and pa != pb:
        clues.append(
            AssignmentClue(
                kind="page_number_ref",
                weight=1.0,
                summary=f"Distinct page numbers p.{pa} vs p.{pb} cannot belong to the same page",
            )
        )
        return 0.08, clues

    ha, fa = hf_a
    hb, fb = hf_b
    shared_hf = False
    if (ha and hb and ha == hb) or (fa and fb and fa == fb):
        shared_hf = True
        clues.append(AssignmentClue(kind="header_footer_template", weight=0.14, summary="Matching header/footer pattern"))
        signals.append((0.14, 0.90))

    toks_a = _extract_tokens(a.ocr_text)
    toks_b = _extract_tokens(b.ocr_text)
    if toks_a and toks_b:
        jaccard = len(toks_a & toks_b) / max(len(toks_a | toks_b), 1)
        same_page_bonus = 0.30 if (pa is not None and pb == pa) else 0.0
        content_sim = min(1.0, 0.30 + 1.50 * jaccard + same_page_bonus)
        signals.append((0.18, content_sim))
        clues.append(AssignmentClue(kind="content_continuity", weight=0.18, summary=f"OCR token continuity {content_sim:.2f}"))

    w_sum = sum(w for w, _ in signals)
    total = sum(w * s for w, s in signals) / max(w_sum, 1e-6)
    return round(min(1.0, max(0.0, total)), 4), clues


def analyze_multi_page_documents(
    fragments: list[MultiPageFragmentInput],
    config: MultiPageConfig | None = None,
) -> MultiPageIntelligenceResult:
    """Cluster fragments into explainable pages, infer document sequence, and detect front/back clues."""
    started = time.perf_counter()
    cfg = config or MultiPageConfig()
    n = len(fragments)

    # Preserve single-page behavior cleanly without inventing fake page splits
    if n == 0 or cfg.single_page_mode:
        assigns = [
            FragmentPageAssignment(
                fragment_id=f.fragment_id,
                fragment_code=f.fragment_code,
                suggested_cluster_id="P01" if n > 0 else None,
                suggested_page_index=1 if n > 0 else None,
                status="assigned" if n > 0 else "unassigned_uncertain",
                confidence=1.0 if n > 0 else 0.0,
                clues=[AssignmentClue(kind="dimensions", weight=1.0, summary="Single-page mode preserved")],
            )
            for f in fragments
        ]
        clusters = (
            [
                SuggestedPageCluster(
                    cluster_id="P01",
                    suggested_order=1,
                    page_number_hint=1,
                    template_signature=_template_sig(fragments[0]),
                    fragment_ids=[f.fragment_id for f in fragments],
                    mean_confidence=1.0,
                    ordering_confidence=1.0,
                    ordering_clues=["Single-page project behavior preserved"],
                )
            ]
            if n > 0
            else []
        )
        return MultiPageIntelligenceResult(
            algorithm_version=MULTIPAGE_VERSION,
            clusters=clusters,
            assignments=assigns,
            unassigned_fragments=[],
            detected_patterns=[],
            front_back_links=[],
            diagnostics=MultiPageDiagnostics(
                total_fragments=n,
                assigned_count=n,
                unassigned_count=0,
                cluster_count=len(clusters),
                front_back_pairs_found=0,
                repeated_patterns_found=0,
                single_page_preserved=True,
                notes=["single_page_mode_preserved"],
            ),
            processing_ms=round((time.perf_counter() - started) * 1000.0, 2),
        )

    hf_map = {f.fragment_id: _extract_header_footer_candidates(f) for f in fragments}

    # Build full similarity cache O(N^2) with explainable clues
    sim_matrix: dict[tuple[int, int], float] = {}
    clue_matrix: dict[tuple[int, int], list[AssignmentClue]] = {}
    for i in range(n):
        for j in range(i + 1, n):
            sim, cl = _pairwise_affinity(fragments[i], fragments[j], hf_map[fragments[i].fragment_id], hf_map[fragments[j].fragment_id])
            sim_matrix[(i, j)] = sim
            sim_matrix[(j, i)] = sim
            clue_matrix[(i, j)] = cl
            clue_matrix[(j, i)] = cl

    # Average-link agglomerative clustering stopping cleanly below min_cluster_similarity and respecting page-hint separation
    frag_hints = [_extract_page_hint(f.ocr_text) for f in fragments]
    groups: list[list[int]] = [[i] for i in range(n)]
    while len(groups) > 1:
        if cfg.target_page_count and len(groups) <= cfg.target_page_count:
            break
        best_sim = -1.0
        best_pair = (-1, -1)
        for a_idx in range(len(groups)):
            hints_a = {frag_hints[u] for u in groups[a_idx] if frag_hints[u] is not None}
            for b_idx in range(a_idx + 1, len(groups)):
                hints_b = {frag_hints[v] for v in groups[b_idx] if frag_hints[v] is not None}
                if hints_a and hints_b and hints_a.isdisjoint(hints_b):
                    continue
                ga, gb = groups[a_idx], groups[b_idx]
                pair_vals = [sim_matrix[(u, v)] for u in ga for v in gb]
                avg_sim = sum(pair_vals) / max(len(pair_vals), 1)
                if avg_sim > best_sim:
                    best_sim = avg_sim
                    best_pair = (a_idx, b_idx)

        if best_pair[0] < 0 or (best_sim < cfg.min_cluster_similarity and not cfg.target_page_count):
            break

        i_m, j_m = best_pair
        merged = groups[i_m] + groups[j_m]
        groups = [g for idx_g, g in enumerate(groups) if idx_g not in (i_m, j_m)]
        groups.append(merged)

    # Separate true multi-fragment / strong clusters from isolated weak singletons
    raw_clusters: list[list[int]] = []
    singleton_indices: list[int] = []
    for g in groups:
        if len(g) >= 2:
            raw_clusters.append(g)
        else:
            singleton_indices.append(g[0])

    # Evaluate each fragment against candidate clusters; avoid forcing low-confidence or ambiguous assignments
    prelim_clusters: dict[int, list[int]] = {cid: list(g) for cid, g in enumerate(raw_clusters)}
    if not prelim_clusters and n >= 2:
        # Fallback if min_cluster_similarity prevented any merge: keep top-cohesion pairs as provisional or leave uncertain
        pass

    frag_eval: dict[int, tuple[int | None, float, int | None, float | None, list[AssignmentClue], str | None]] = {}

    for i in range(n):
        if not prelim_clusters:
            frag_eval[i] = (
                None,
                0.0,
                None,
                None,
                [],
                "weak_cross_fragment_evidence_no_reliable_cluster",
            )
            continue

        scores_per_cluster: list[tuple[float, int, list[AssignmentClue]]] = []
        for cid, members in prelim_clusters.items():
            peers = [m for m in members if m != i]
            if not peers:
                continue
            avg = sum(sim_matrix[(i, p)] for p in peers) / len(peers)
            rep_clues = clue_matrix[(i, peers[0])]
            scores_per_cluster.append((round(avg, 4), cid, rep_clues))

        scores_per_cluster.sort(key=lambda t: t[0], reverse=True)
        if not scores_per_cluster:
            frag_eval[i] = (None, 0.0, None, None, [], "isolated_fragment_insufficient_evidence")
            continue

        best_s, best_cid, best_clues = scores_per_cluster[0]
        ru_s, ru_cid = (scores_per_cluster[1][0], scores_per_cluster[1][1]) if len(scores_per_cluster) > 1 else (None, None)

        ambiguous_tie = ru_s is not None and (best_s - ru_s) < 0.04 and best_s < 0.72
        if best_s < cfg.min_assignment_confidence or ambiguous_tie:
            reason = (
                f"Ambiguous near-tie between clusters ({best_s:.2f} vs {ru_s:.2f})"
                if ambiguous_tie
                else f"Confidence {best_s:.2f} below threshold {cfg.min_assignment_confidence:.2f}"
            )
            frag_eval[i] = (None, best_s, ru_cid, ru_s, best_clues, reason)
        else:
            frag_eval[i] = (best_cid, best_s, ru_cid, ru_s, best_clues, None)

    # Collect kept clusters and infer semantic page sequence
    cluster_members: dict[int, list[int]] = {}
    for i, (cid, _, _, _, _, _) in frag_eval.items():
        if cid is not None:
            cluster_members.setdefault(cid, []).append(i)

    cluster_meta: list[dict] = []
    for cid, m_indices in sorted(cluster_members.items()):
        texts = [fragments[m].ocr_text for m in m_indices if fragments[m].ocr_text.strip()]
        combined_text = "\n".join(texts)
        page_hints = [_extract_page_hint(t) for t in texts]
        valid_hints = [ph for ph in page_hints if ph is not None]
        page_hint = Counter(valid_hints).most_common(1)[0][0] if valid_hints else None

        headers = [hf_map[fragments[m].fragment_id][0] for m in m_indices if hf_map[fragments[m].fragment_id][0]]
        footers = [hf_map[fragments[m].fragment_id][1] for m in m_indices if hf_map[fragments[m].fragment_id][1]]
        ext_hdr = Counter(headers).most_common(1)[0][0] if headers else None
        ext_ftr = Counter(footers).most_common(1)[0][0] if footers else None

        sigs = [_template_sig(fragments[m]) for m in m_indices]
        dom_sig = Counter(sigs).most_common(1)[0][0]

        has_cont = bool(_CONTINUATION_RE.search(combined_text))
        is_appendix = bool(re.search(r"\b(appendix|conclusion|references)\b", combined_text, re.IGNORECASE))
        is_cover = bool(re.search(r"\b(report|title|chapter\s+1|part\s+i\b)\b", combined_text, re.IGNORECASE))

        ordering_clues: list[str] = []
        ord_conf = 0.45
        if page_hint is not None:
            ordering_clues.append(f"Detected explicit page marker #{page_hint}")
            ord_conf = 0.92
        if ext_hdr:
            ordering_clues.append(f"Header pattern: '{ext_hdr[:40]}'")
            ord_conf = max(ord_conf, 0.72)
        if ext_ftr:
            ordering_clues.append(f"Footer pattern: '{ext_ftr[:40]}'")
            ord_conf = max(ord_conf, 0.75)
        if has_cont:
            ordering_clues.append("Continuation/sequence phrasing detected")
            ord_conf = max(ord_conf, 0.68)
        if not ordering_clues:
            ordering_clues.append(f"Template/layout fallback ({dom_sig})")

        # Deterministic sort key: explicit page numbers first, then structural priority (cover < body < continuation/appendix), then ID
        structural_rank = 0 if is_cover else (2 if is_appendix else (1 if not has_cont else 1))
        sort_key = (
            0 if page_hint is not None else 1,
            page_hint if page_hint is not None else structural_rank,
            min(fragments[m].fragment_code for m in m_indices),
        )
        cluster_meta.append(
            {
                "raw_cid": cid,
                "members": m_indices,
                "page_hint": page_hint,
                "header": ext_hdr,
                "footer": ext_ftr,
                "sig": dom_sig,
                "ord_conf": round(ord_conf, 4),
                "ord_clues": ordering_clues,
                "sort_key": sort_key,
            }
        )

    cluster_meta.sort(key=lambda d: d["sort_key"])
    raw_to_order_id: dict[int, tuple[str, int]] = {}
    suggested_clusters: list[SuggestedPageCluster] = []
    for order_idx, meta in enumerate(cluster_meta, start=1):
        cluster_label = f"PAGE-{order_idx:02d}"
        raw_to_order_id[meta["raw_cid"]] = (cluster_label, order_idx)
        m_confs = [frag_eval[m][1] for m in meta["members"]]
        mean_c = round(sum(m_confs) / max(len(m_confs), 1), 4)
        suggested_clusters.append(
            SuggestedPageCluster(
                cluster_id=cluster_label,
                suggested_order=order_idx,
                page_number_hint=meta["page_hint"],
                extracted_header=meta["header"],
                extracted_footer=meta["footer"],
                template_signature=meta["sig"],
                fragment_ids=[fragments[m].fragment_id for m in meta["members"]],
                mean_confidence=mean_c,
                ordering_confidence=meta["ord_conf"],
                ordering_clues=meta["ord_clues"],
            )
        )

    # Build final assignment & unassigned arrays
    assignments: list[FragmentPageAssignment] = []
    unassigned: list[FragmentPageAssignment] = []
    for i, frag in enumerate(fragments):
        raw_cid, conf, ru_cid, ru_conf, cl, reason = frag_eval[i]
        if raw_cid is not None and raw_cid in raw_to_order_id:
            clabel, p_order = raw_to_order_id[raw_cid]
            ru_label = raw_to_order_id[ru_cid][0] if ru_cid is not None and ru_cid in raw_to_order_id else None
            item = FragmentPageAssignment(
                fragment_id=frag.fragment_id,
                fragment_code=frag.fragment_code,
                suggested_cluster_id=clabel,
                suggested_page_index=p_order,
                status="assigned",
                confidence=conf,
                runner_up_cluster_id=ru_label,
                runner_up_confidence=ru_conf,
                clues=cl,
            )
            assignments.append(item)
        else:
            ru_label = raw_to_order_id[ru_cid][0] if ru_cid is not None and ru_cid in raw_to_order_id else None
            item = FragmentPageAssignment(
                fragment_id=frag.fragment_id,
                fragment_code=frag.fragment_code,
                suggested_cluster_id=None,
                suggested_page_index=None,
                status="unassigned_uncertain",
                confidence=conf,
                runner_up_cluster_id=ru_label,
                runner_up_confidence=ru_conf,
                clues=cl,
                uncertainty_reason=reason or "Insufficient confidence to assign automatically.",
            )
            assignments.append(item)
            unassigned.append(item)

    # Detect recurring header/footer/template patterns across clusters
    detected_patterns: list[DetectedHeaderFooterPattern] = []
    hdr_groups: dict[str, tuple[set[str], list[str], str]] = {}
    ftr_groups: dict[str, tuple[set[str], list[str], str]] = {}
    for cl in suggested_clusters:
        if cl.extracted_header:
            cids, fids, _ = hdr_groups.setdefault(cl.extracted_header, (set(), [], cl.template_signature))
            cids.add(cl.cluster_id)
            fids.extend(cl.fragment_ids)
        if cl.extracted_footer:
            cids, fids, _ = ftr_groups.setdefault(cl.extracted_footer, (set(), [], cl.template_signature))
            cids.add(cl.cluster_id)
            fids.extend(cl.fragment_ids)

    for text_val, (cids, fids, sig) in hdr_groups.items():
        if len(cids) >= 2 or len(fids) >= 2:
            detected_patterns.append(
                DetectedHeaderFooterPattern(
                    role="header",
                    normalized_text=text_val,
                    occurrence_count=len(fids),
                    cluster_ids=sorted(cids),
                    fragment_ids=fids,
                    layout_signature=sig,
                )
            )
    for text_val, (cids, fids, sig) in ftr_groups.items():
        if len(cids) >= 2 or len(fids) >= 2:
            detected_patterns.append(
                DetectedHeaderFooterPattern(
                    role="footer",
                    normalized_text=text_val,
                    occurrence_count=len(fids),
                    cluster_ids=sorted(cids),
                    fragment_ids=fids,
                    layout_signature=sig,
                )
            )

    # Detect front/back relationships where evidence exists
    front_back_links: list[FrontBackLinkSuggestion] = []
    if cfg.allow_front_back_detection and len(suggested_clusters) >= 2:
        frag_by_id = {f.fragment_id: f for f in fragments}
        for i in range(len(suggested_clusters)):
            for j in range(i + 1, len(suggested_clusters)):
                ca, cb = suggested_clusters[i], suggested_clusters[j]
                fa_list = [frag_by_id[fid] for fid in ca.fragment_ids]
                fb_list = [frag_by_id[fid] for fid in cb.fragment_ids]
                text_a = " ".join(f.ocr_text for f in fa_list)
                text_b = " ".join(f.ocr_text for f in fb_list)

                ev: list[str] = []
                fb_score = 0.0

                # Parity clue: consecutive pages (odd front, even back e.g. 1 & 2)
                if ca.page_number_hint and cb.page_number_hint and cb.page_number_hint == ca.page_number_hint + 1 and ca.page_number_hint % 2 == 1:
                    ev.append(f"Consecutive recto/verso page parity (p.{ca.page_number_hint} -> p.{cb.page_number_hint})")
                    fb_score += 0.45

                if _FRONT_BACK_RE.search(text_a) or _FRONT_BACK_RE.search(text_b):
                    ev.append("Explicit front/back/recto/verso wording detected")
                    fb_score += 0.38

                # Matching total pixel area / paper tint indicates physical two-sided cut leaf
                area_a = sum(f.area_px for f in fa_list)
                area_b = sum(f.area_px for f in fb_list)
                sheet_ratio = min(area_a, area_b) / max(area_a, area_b, 1.0)
                if sheet_ratio >= 0.85:
                    ev.append(f"Matching aggregate leaf area ({sheet_ratio:.2f})")
                    fb_score += 0.25

                if fb_score >= 0.62:
                    front_back_links.append(
                        FrontBackLinkSuggestion(
                            cluster_a_id=ca.cluster_id,
                            cluster_b_id=cb.cluster_id,
                            suggested_front_cluster_id=ca.cluster_id,
                            suggested_back_cluster_id=cb.cluster_id,
                            confidence=round(min(1.0, fb_score), 4),
                            evidence=ev,
                        )
                    )

    elapsed_ms = round((time.perf_counter() - started) * 1000.0, 2)
    notes: list[str] = []
    if unassigned:
        notes.append(f"{len(unassigned)}_fragments_kept_unassigned_due_to_low_confidence")
    if front_back_links:
        notes.append(f"{len(front_back_links)}_front_back_relationships_detected")

    return MultiPageIntelligenceResult(
        algorithm_version=MULTIPAGE_VERSION,
        clusters=suggested_clusters,
        assignments=assignments,
        unassigned_fragments=unassigned,
        detected_patterns=detected_patterns,
        front_back_links=front_back_links,
        diagnostics=MultiPageDiagnostics(
            total_fragments=n,
            assigned_count=len(assignments) - len(unassigned),
            unassigned_count=len(unassigned),
            cluster_count=len(suggested_clusters),
            front_back_pairs_found=len(front_back_links),
            repeated_patterns_found=len(detected_patterns),
            single_page_preserved=False,
            notes=notes,
        ),
        processing_ms=elapsed_ms,
    )
