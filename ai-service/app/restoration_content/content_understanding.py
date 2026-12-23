"""Content intelligence: advisory doc-type suggestion, table/diagram continuity, degraded regions."""

from __future__ import annotations

import math
import time
from typing import Any

import cv2
import numpy as np

from app.restoration_content.models import (
    PHASE17_VERSION,
    ContentIntelligenceResult,
    ContinuityVector,
    DegradedRegionBox,
    DiagramContinuityAnalysis,
    DocumentTypeKind,
    DocumentTypeSuggestion,
    TableStructureAnalysis,
)


def _cluster_coords(values: list[float], tol: float = 14.0) -> list[float]:
    if not values:
        return []
    ordered = sorted(values)
    groups: list[list[float]] = [[ordered[0]]]
    for v in ordered[1:]:
        if abs(v - groups[-1][-1]) <= tol:
            groups[-1].append(v)
        else:
            groups.append([v])
    return [sum(g) / len(g) for g in groups]


def analyze_table_structure(fragments: list[dict[str, Any]]) -> TableStructureAnalysis:
    """Analyze horizontal/vertical line anchors to estimate table grid regularity & cross-seam vectors."""
    h_count = 0
    v_count = 0
    h_ys: list[float] = []
    v_xs: list[float] = []
    vectors: list[ContinuityVector] = []

    for frag in fragments:
        vis = frag.get("visual") or {}
        geo = frag.get("geometry") or {}
        w = float(geo.get("width") or frag.get("width") or 200.0)
        h = float(geo.get("height") or frag.get("height") or 200.0)
        h_count += int(vis.get("horizontal_line_count") or 0)
        v_count += int(vis.get("vertical_line_count") or 0)

        for anchor in vis.get("line_continuity_anchors") or []:
            orient = anchor.get("orientation", "horizontal")
            x1 = float(anchor.get("x1", 0.0))
            y1 = float(anchor.get("y1", 0.0))
            x2 = float(anchor.get("x2", 0.0))
            y2 = float(anchor.get("y2", 0.0))
            length = float(anchor.get("length_px") or math.hypot(x2 - x1, y2 - y1))
            near_border = (
                min(x1, x2) <= w * 0.16
                or max(x1, x2) >= w * 0.84
                or min(y1, y2) <= h * 0.16
                or max(y1, y2) >= h * 0.84
            )
            if orient == "horizontal":
                h_ys.append(0.5 * (y1 + y2))
            elif orient == "vertical":
                v_xs.append(0.5 * (x1 + x2))

            angle = math.degrees(math.atan2(y2 - y1, x2 - x1))
            vectors.append(
                ContinuityVector(
                    orientation="horizontal" if orient == "horizontal" else "vertical",
                    anchor_x=round(0.5 * (x1 + x2), 1),
                    anchor_y=round(0.5 * (y1 + y2), 1),
                    angle_deg=round(angle, 1),
                    length_px=round(length, 1),
                    near_boundary=near_border,
                )
            )

    row_lines = _cluster_coords(h_ys, tol=16.0)
    col_lines = _cluster_coords(v_xs, tol=16.0)
    est_rows = max(0, len(row_lines) - 1) if len(row_lines) >= 2 else len(row_lines)
    est_cols = max(0, len(col_lines) - 1) if len(col_lines) >= 2 else len(col_lines)

    # Regularity based on spacing uniformity across clustered grid bars
    regularity = 0.0
    spacings: list[float] = []
    if len(row_lines) >= 3:
        spacings.extend(row_lines[i + 1] - row_lines[i] for i in range(len(row_lines) - 1))
    if len(col_lines) >= 3:
        spacings.extend(col_lines[i + 1] - col_lines[i] for i in range(len(col_lines) - 1))
    if spacings:
        mean_s = sum(spacings) / len(spacings)
        std_s = math.sqrt(sum((s - mean_s) ** 2 for s in spacings) / len(spacings))
        regularity = max(0.0, min(1.0, 1.0 - (std_s / max(mean_s, 1.0))))
    elif h_count >= 1 and v_count >= 1:
        regularity = 0.65

    has_table = (h_count >= 1 and v_count >= 1) or (h_count + v_count >= 4)
    return TableStructureAnalysis(
        has_table_structure=has_table,
        horizontal_lines=h_count,
        vertical_lines=v_count,
        estimated_rows=est_rows,
        estimated_cols=est_cols,
        grid_regularity_score=round(regularity, 4),
        continuity_vectors=vectors[:24],
    )


def analyze_diagram_continuity(fragments: list[dict[str, Any]]) -> DiagramContinuityAnalysis:
    """Assess non-axis chart/diagram stroke density and dominant stroke orientations."""
    if not fragments:
        return DiagramContinuityAnalysis()

    densities: list[float] = []
    hist_accum = np.zeros(8, dtype=np.float64)
    border_exits = 0

    for frag in fragments:
        vis = frag.get("visual") or {}
        geo = frag.get("geometry") or {}
        w = float(geo.get("width") or frag.get("width") or 200.0)
        h = float(geo.get("height") or frag.get("height") or 200.0)
        densities.append(float(vis.get("diagram_stroke_density") or 0.0))
        grad_h = vis.get("gradient_orientation_hist_8") or []
        if len(grad_h) == 8:
            hist_accum += np.asarray(grad_h, dtype=np.float64)

        for anchor in vis.get("line_continuity_anchors") or []:
            x1 = float(anchor.get("x1", 0.0))
            y1 = float(anchor.get("y1", 0.0))
            x2 = float(anchor.get("x2", 0.0))
            y2 = float(anchor.get("y2", 0.0))
            if min(x1, x2) <= w * 0.15 or max(x1, x2) >= w * 0.85 or min(y1, y2) <= h * 0.15 or max(y1, y2) >= h * 0.85:
                border_exits += 1

    mean_density = float(sum(densities) / max(len(densities), 1))
    dom_angles: list[float] = []
    if float(hist_accum.sum()) > 1e-6:
        top_bins = np.argsort(-hist_accum)[:3]
        dom_angles = [round(float(idx) * 22.5, 1) for idx in top_bins if hist_accum[idx] > 0.0]

    # Diagonal energy across non-axis bins [1,2,3,5,6,7] indicates curves/charts rather than pure text/tables
    total_h = float(hist_accum.sum())
    diag_ratio = float(hist_accum[[1, 2, 3, 5, 6, 7]].sum() / total_h) if total_h > 1e-6 else 0.0
    readiness = min(1.0, 0.55 * min(1.0, mean_density / 0.12) + 0.25 * diag_ratio + 0.20 * min(1.0, border_exits / 4.0))
    has_diag = mean_density >= 0.035 and (diag_ratio >= 0.35 or border_exits >= 1)

    return DiagramContinuityAnalysis(
        has_diagram_structure=has_diag,
        stroke_density=round(mean_density, 4),
        dominant_stroke_orientations_deg=dom_angles,
        border_exit_strokes=border_exits,
        continuity_readiness_score=round(readiness, 4),
    )


def suggest_document_type(
    fragments: list[dict[str, Any]],
    table: TableStructureAnalysis,
    diagram: DiagramContinuityAnalysis,
) -> DocumentTypeSuggestion:
    """Classify likely document category strictly as an advisory suggestion (never blocking)."""
    if not fragments:
        return DocumentTypeSuggestion()

    text_votes = 0.0
    hand_votes = 0.0
    photo_votes = 0.0
    table_votes = 0.0
    diag_votes = 0.0
    clues: list[str] = []

    for frag in fragments:
        vis = frag.get("visual") or {}
        ocr = frag.get("ocr") or {}
        hints = set(vis.get("content_type_hints") or [])
        photo_ratio = float(vis.get("photographic_region_ratio") or 0.0)
        ink = float(vis.get("ink_coverage_ratio") or 0.0)
        entropy = float(vis.get("texture_entropy") or 0.0)
        ocr_boxes = int(ocr.get("box_count") or 0)
        ocr_conf = float(ocr.get("mean_confidence") or 0.0)

        if "tabular" in hints or "ruled_or_table_edge" in hints:
            table_votes += 1.0
        if "diagram_or_dense_strokes" in hints:
            diag_votes += 0.9
        if "photographic_or_illustration" in hints or photo_ratio >= 0.22:
            photo_votes += max(0.8, min(1.5, photo_ratio * 2.5))

        if ocr_boxes >= 1 and ocr_conf >= 0.65:
            text_votes += 1.1
        elif "text_or_handwriting_candidate" in hints:
            # High curvy gradient entropy with moderate ink yet weak printed OCR suggests handwritten strokes
            if ocr_boxes == 0 and ink >= 0.04 and entropy >= 1.5:
                hand_votes += 1.0
            else:
                text_votes += 0.65

    if table.has_table_structure:
        table_votes += 1.2 + 0.6 * table.grid_regularity_score
        clues.append(f"detected_table_grid:{table.horizontal_lines}H_{table.vertical_lines}V")
    if diagram.has_diagram_structure:
        diag_votes += 1.0 + 0.5 * diagram.continuity_readiness_score
        clues.append(f"diagram_strokes:density={diagram.stroke_density:.3f}")
    if text_votes > 0:
        clues.append(f"printed_text_signal:{text_votes:.1f}")
    if hand_votes > 0:
        clues.append(f"handwriting_stroke_signal:{hand_votes:.1f}")
    if photo_votes > 0:
        clues.append(f"photographic_chroma_signal:{photo_votes:.1f}")

    raw_scores: dict[str, float] = {
        "printed_text": text_votes,
        "tabular_ledger": table_votes,
        "technical_diagram": diag_votes,
        "handwritten_notes": hand_votes,
        "photographic_scan": photo_votes,
    }
    total = sum(raw_scores.values())
    if total <= 1e-6:
        return DocumentTypeSuggestion(
            suggested_type="unknown",
            confidence=0.25,
            is_advisory_only=True,
            hard_dependency=False,
            scores_by_type={k: 0.0 for k in raw_scores},
            clues=["insufficient_content_signal_advisory_only"],
        )

    probs = {k: round(v / total, 4) for k, v in raw_scores.items()}
    ranked = sorted(probs.items(), key=lambda kv: kv[1], reverse=True)
    top_type, top_prob = ranked[0]
    second_prob = ranked[1][1] if len(ranked) > 1 else 0.0

    chosen: DocumentTypeKind
    if top_prob < 0.42 and second_prob >= 0.25:
        chosen = "mixed_document"
        conf = round(top_prob + second_prob, 4)
        clues.append("multiple_content_modalities_present")
    else:
        chosen = top_type  # type: ignore[assignment]
        conf = round(min(0.95, 0.45 + 0.50 * top_prob), 4)

    return DocumentTypeSuggestion(
        suggested_type=chosen,
        confidence=conf,
        is_advisory_only=True,
        hard_dependency=False,
        scores_by_type=probs,
        clues=clues,
    )


def detect_degraded_regions_in_image(
    rgb: np.ndarray,
    mask: np.ndarray | None = None,
    *,
    fragment_id: str | None = None,
    fragment_code: str | None = None,
) -> list[DegradedRegionBox]:
    """Scan interior paper pixels for fold creases, stains, faded zones, and damaged borders."""
    h, w = rgb.shape[:2]
    if h < 24 or w < 24:
        return []

    fg = (mask > 0) if mask is not None else np.ones((h, w), dtype=bool)
    if int(np.count_nonzero(fg)) < 120:
        return []

    lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB).astype(np.float32)
    l_ch = lab[:, :, 0]
    a_ch = lab[:, :, 1]
    b_ch = lab[:, :, 2]

    # Baseline clean paper estimation from upper luminance quartiles inside foreground
    fg_l = l_ch[fg]
    paper_l = float(np.percentile(fg_l, 75))
    paper_a = float(np.median(a_ch[fg]))
    paper_b = float(np.median(b_ch[fg]))

    regions: list[DegradedRegionBox] = []
    idx = 0

    # 1. Stain / discoloration patches: localized chroma shift + moderate darkening
    chroma_delta = np.hypot(a_ch - paper_a, b_ch - paper_b)
    l_drop = np.maximum(0.0, paper_l - l_ch)
    stain_mask = fg & ((chroma_delta > 16.0) | ((chroma_delta > 9.5) & (l_drop > 28.0)))
    stain_u8 = stain_mask.astype(np.uint8) * 255
    stain_u8 = cv2.morphologyEx(stain_u8, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8))
    num_s, _, stats_s, _ = cv2.connectedComponentsWithStats(stain_u8, connectivity=8)
    min_area = max(36, int(h * w * 0.008))
    for lbl in range(1, num_s):
        bx, by, bw, bh, area = [int(v) for v in stats_s[lbl]]
        if area < min_area or (bw >= w * 0.92 and bh >= h * 0.92):
            continue
        idx += 1
        sev = round(min(1.0, float(np.mean(chroma_delta[by : by + bh, bx : bx + bw])) / 35.0), 3)
        regions.append(
            DegradedRegionBox(
                region_id=f"deg-{idx}",
                fragment_id=fragment_id,
                fragment_code=fragment_code,
                kind="stain_discoloration",
                x=bx,
                y=by,
                width=bw,
                height=bh,
                severity=sev,
                confidence=round(min(0.95, 0.55 + 0.40 * sev), 3),
                requires_review=True,
                summary=f"Localized discoloration/stain ({area}px, delta_chroma={sev:.2f})",
            )
        )

    # 2. Fold creases: elongated mid-contrast shadow ridges spanning across paper interior
    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY).astype(np.float32)
    smooth = cv2.GaussianBlur(gray, (21, 21), 0)
    ridge = np.maximum(0.0, smooth - gray)
    crease_mask = fg & (ridge > 10.0) & (gray > 75.0)
    crease_u8 = cv2.morphologyEx(crease_mask.astype(np.uint8) * 255, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8))
    num_c, _, stats_c, _ = cv2.connectedComponentsWithStats(crease_u8, connectivity=8)
    for lbl in range(1, num_c):
        bx, by, bw, bh, area = [int(v) for v in stats_c[lbl]]
        aspect = max(bw, bh) / max(min(bw, bh), 1)
        if area < max(40, min_area) or aspect < 3.2 or max(bw, bh) < min(w, h) * 0.25:
            continue
        idx += 1
        sev = round(min(1.0, max(bw, bh) / max(w, h, 1) * 0.85), 3)
        regions.append(
            DegradedRegionBox(
                region_id=f"deg-{idx}",
                fragment_id=fragment_id,
                fragment_code=fragment_code,
                kind="fold_crease",
                x=bx,
                y=by,
                width=bw,
                height=bh,
                severity=sev,
                confidence=0.72,
                requires_review=True,
                summary=f"Elongated crease/fold shadow ({bw}x{bh}px)",
            )
        )

    # 3. Faded / low-contrast zones (e.g., washed out text regions)
    if float(np.std(l_ch[fg])) < 14.0 and paper_l > 215.0:
        idx += 1
        regions.append(
            DegradedRegionBox(
                region_id=f"deg-{idx}",
                fragment_id=fragment_id,
                fragment_code=fragment_code,
                kind="faded_low_contrast",
                x=0,
                y=0,
                width=w,
                height=h,
                severity=0.45,
                confidence=0.68,
                requires_review=True,
                summary="Low foreground contrast detected; contrast recovery may aid legibility.",
            )
        )

    return regions[:24]


def analyze_content_intelligence(
    fragments: list[dict[str, Any]],
    images_with_masks: list[tuple[str, str, np.ndarray, np.ndarray | None]] | None = None,
) -> ContentIntelligenceResult:
    """Run non-blocking Phase 17 content understanding across a page's fragments."""
    started = time.perf_counter()
    table = analyze_table_structure(fragments)
    diagram = analyze_diagram_continuity(fragments)
    doc_type = suggest_document_type(fragments, table, diagram)

    degraded: list[DegradedRegionBox] = []
    if images_with_masks:
        for fid, fcode, rgb, mask in images_with_masks:
            degraded.extend(detect_degraded_regions_in_image(rgb, mask, fragment_id=fid, fragment_code=fcode))

    script_counts: dict[str, int] = {}
    for frag in fragments:
        ocr = frag.get("ocr") or {}
        if ocr.get("status") == "completed":
            sc = str(ocr.get("script") or "latin")
            script_counts[sc] = script_counts.get(sc, 0) + 1

    elapsed_ms = round((time.perf_counter() - started) * 1000.0, 2)
    return ContentIntelligenceResult(
        algorithm_version=PHASE17_VERSION,
        document_type_suggestion=doc_type,
        table_structure=table,
        diagram_continuity=diagram,
        degraded_regions=degraded,
        review_recommended=len(degraded) > 0,
        ocr_script_summary=script_counts,
        processing_ms=elapsed_ms,
    )
