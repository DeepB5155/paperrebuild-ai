"""End-to-end Phase 9 pairwise matching orchestrator and top-K candidate selection."""

from __future__ import annotations

import math
import time

import numpy as np

from app.matching.candidate_filter import generate_filtered_edge_pairs, wrap_angle_deg
from app.matching.content_matching import evaluate_ocr_continuity
from app.matching.edge_matching import (
    compute_fast_edge_shape_score,
    evaluate_edge_pair_geometry_and_shape,
    prepare_fragment_cache,
)
from app.matching.models import (
    MATCHING_VERSION,
    CandidateMatchOutput,
    FragmentMatchInput,
    MatchingConfig,
    MatchingRunResult,
)
from app.matching.pixel_matching import _cosine_similarity, evaluate_visual_and_color_continuity
from app.matching.scoring import compute_normalized_score


def _dominant_line_axis_deg(frag: FragmentMatchInput) -> float | None:
    """Return dominant axial ruled/grid orientation mod 180 deg even when sparse diagonal cross-strokes exist."""
    anchors = frag.visual.line_continuity_anchors if frag.visual else []
    segs: list[tuple[float, float]] = []
    total_len = 0.0
    for a in anchors:
        dx = float(a.x2 - a.x1)
        dy = float(a.y2 - a.y1)
        seg_len = math.hypot(dx, dy)
        if seg_len < 20.0:
            continue
        ang = (math.degrees(math.atan2(dy, dx)) + 180.0) % 180.0
        segs.append((ang, seg_len))
        total_len += seg_len
    if len(segs) < 2 or total_len < 50.0:
        return None

    # Find strongest axial mode within +/-10 deg so diagonal cross-marks don't hide clean ruled lines
    best_center = 0.0
    best_weight = 0.0
    for cand_ang, _ in segs:
        w_sum = sum(
            w for a, w in segs if abs(((cand_ang - a) + 90.0) % 180.0 - 90.0) <= 10.0
        )
        if w_sum > best_weight:
            best_weight = w_sum
            best_center = cand_ang

    if best_weight < max(45.0, 0.48 * total_len):
        return None

    inliers = [(a, w) for a, w in segs if abs(((best_center - a) + 90.0) % 180.0 - 90.0) <= 12.0]
    if len(inliers) < 2:
        return None
    sum_cos = sum(w * math.cos(2.0 * math.radians(a)) for a, w in inliers)
    sum_sin = sum(w * math.sin(2.0 * math.radians(a)) for a, w in inliers)
    return (0.5 * math.degrees(math.atan2(sum_sin, sum_cos)) + 180.0) % 180.0


def run_pairwise_matching(
    fragments: list[FragmentMatchInput],
    config: MatchingConfig | None = None,
) -> MatchingRunResult:
    """Generate filtered edge-pair candidates, score signals transparently, and retain Top-K."""
    started = time.perf_counter()
    cfg = config or MatchingConfig()

    caches = [prepare_fragment_cache(f) for f in fragments]
    line_axes = [_dominant_line_axis_deg(f) for f in fragments]
    grouped_pairs, filtered_out = generate_filtered_edge_pairs(fragments, cfg)
    best_per_fragment_pair: list[CandidateMatchOutput] = []

    w = cfg.weights
    # Upper-bound denominator assuming visual/color/ocr might achieve 1.0 (when OCR is enabled vs disabled)
    base_denom = w.geometry + w.edge + w.visual + w.color

    # Compute page-wide OCR orientation consensus when multiple pieces carry reliable text baselines
    ocr_angles = [
        f.ocr.dominant_orientation_deg
        for f in fragments
        if f.ocr and f.ocr.status == "completed" and f.ocr.mean_confidence >= 0.45
    ]
    has_page_ocr_consensus = (
        len(ocr_angles) >= 2
        and all(abs(wrap_angle_deg(a - ocr_angles[0])) <= 22.0 for a in ocr_angles[1:])
    )

    for idx_a, idx_b, edge_cands in grouped_pairs:
        frag_a = fragments[idx_a]
        frag_b = fragments[idx_b]
        ca = caches[idx_a]
        cb = caches[idx_b]

        rgb_sim = _cosine_similarity(ca.rgb_hist, cb.rgb_hist, norm_a=ca.rgb_hist_norm, norm_b=cb.rgb_hist_norm)
        tex_sim = _cosine_similarity(ca.tex_hist, cb.tex_hist, norm_a=ca.tex_hist_norm, norm_b=cb.tex_hist_norm)
        pair_hist = (rgb_sim, tex_sim)

        has_ocr = bool(
            frag_a.ocr and frag_b.ocr and frag_a.ocr.status == "completed" and frag_b.ocr.status == "completed"
            and frag_a.ocr.box_count > 0 and frag_b.ocr.box_count > 0
        )
        max_denom = base_denom + (w.ocr if has_ocr else 0.0)
        rest_max = w.visual + w.color + (w.ocr if has_ocr else 0.0)

        pair_candidates: list[CandidateMatchOutput] = []

        for ep in edge_cands:
            len_ratio, edge_s, edge_notes = compute_fast_edge_shape_score(
                ep.seg_a, ep.seg_b, cache_a=ca, cache_b=cb
            )
            max_geo = 0.70 * len_ratio + 0.30
            # Note: upper bound no longer aggressively prunes secondary distinct edge hypotheses

            geo_s, edge_s, tf, geo_notes = evaluate_edge_pair_geometry_and_shape(
                frag_a,
                frag_b,
                ep.seg_a,
                ep.seg_b,
                ep.implied_rotation_deg,
                cache_a=ca,
                cache_b=cb,
                precomputed_edge=(len_ratio, edge_s, edge_notes),
            )
            # Prune severe overlap impossibilities cleanly
            if tf.overlap_penalty_ratio > cfg.max_polygon_overlap_ratio:
                filtered_out += 1
                continue

            anchor_a = (tf.anchor_a_xy[0], tf.anchor_a_xy[1])
            anchor_b = (tf.anchor_b_xy[0], tf.anchor_b_xy[1])

            vis_s, col_s, vis_notes = evaluate_visual_and_color_continuity(
                frag_a,
                frag_b,
                ep.seg_a,
                ep.seg_b,
                tf.relative_rotation_deg,
                anchor_b,
                anchor_a,
                cache_a=ca,
                cache_b=cb,
                pair_hist_sim=pair_hist,
            )
            ocr_s, ocr_notes = evaluate_ocr_continuity(
                frag_a, frag_b, tf.relative_rotation_deg, anchor_b, anchor_a
            )

            all_notes = geo_notes + vis_notes + ocr_notes
            breakdown = compute_normalized_score(
                w,
                geometry_score=geo_s,
                edge_score=edge_s,
                visual_score=vis_s,
                ocr_score=ocr_s,
                color_score=col_s,
                evidence_notes=all_notes,
            )

            is_ambiguous_outer = "straight_outer_margin_ambiguous" in breakdown.evidence_notes
            has_rough_tear = max(ep.seg_a.roughness, ep.seg_b.roughness) >= 2.2
            axis_a, axis_b = line_axes[idx_a], line_axes[idx_b]
            ruled_line_conflict = False
            if axis_a is not None and axis_b is not None:
                line_diff = abs(((axis_a - (axis_b + tf.relative_rotation_deg)) + 90.0) % 180.0 - 90.0)
                if line_diff > 14.0:
                    ruled_line_conflict = True
                    penalized_rl = round(breakdown.normalized_total * 0.42, 4)
                    tier_rl = "high" if penalized_rl >= 0.72 else ("medium" if penalized_rl >= 0.48 else "uncertain")
                    breakdown = breakdown.model_copy(
                        update={
                            "normalized_total": penalized_rl,
                            "confidence_tier": tier_rl,
                            "evidence_notes": list(dict.fromkeys(breakdown.evidence_notes + [f"ruled_line_axis_conflict:{line_diff:.1f}deg"])),
                        }
                    )

            is_strong_torn = (
                not ruled_line_conflict
                and has_rough_tear
                and (
                    "complementary_torn_contour" in breakdown.evidence_notes
                    or "rough_cut_contour_compared" in breakdown.evidence_notes
                    or any(n.startswith("damaged_edge_partial_complement") for n in breakdown.evidence_notes)
                )
                and (edge_s >= 0.72 and tf.overlap_penalty_ratio <= 0.03)
            )

            # Penalize candidates whose implied rotation sharply contradicts RELIABLE OCR baselines
            # (a single low-confidence word guess like "noet" @ 0.635 must not veto a genuine torn seam)
            def _ocr_orient_reliable(ocr_obj) -> bool:
                if not ocr_obj:
                    return False
                return (ocr_obj.box_count >= 2 and ocr_obj.mean_confidence >= 0.58) or (
                    ocr_obj.box_count == 1 and ocr_obj.mean_confidence >= 0.85
                )

            if has_ocr and _ocr_orient_reliable(frag_a.ocr) and _ocr_orient_reliable(frag_b.ocr):
                rot_b_deg = wrap_angle_deg(frag_b.ocr.dominant_orientation_deg + tf.relative_rotation_deg)
                orient_diff = abs(wrap_angle_deg(frag_a.ocr.dominant_orientation_deg - rot_b_deg))
                if orient_diff > 45.0:
                    factor = 0.50 if orient_diff > 110.0 else 0.65
                    penalized_total = round(breakdown.normalized_total * factor, 4)
                    tier = "high" if penalized_total >= 0.72 else ("medium" if penalized_total >= 0.48 else "uncertain")
                    breakdown = breakdown.model_copy(
                        update={
                            "normalized_total": penalized_total,
                            "confidence_tier": tier,
                            "evidence_notes": list(dict.fromkeys(breakdown.evidence_notes + [f"ocr_rotation_conflict_penalized:{orient_diff:.1f}deg"])),
                        }
                    )
                elif ocr_s is not None and ocr_s >= 0.60 and orient_diff <= 12.0 and not is_ambiguous_outer:
                    # Confirmed dual-OCR baseline alignment should not lose to unverified o=None pairs
                    boosted = round(min(0.99, breakdown.normalized_total + 0.045), 4)
                    tier = "high" if boosted >= 0.72 else ("medium" if boosted >= 0.48 else "uncertain")
                    breakdown = breakdown.model_copy(
                        update={
                            "normalized_total": boosted,
                            "confidence_tier": tier,
                            "evidence_notes": list(dict.fromkeys(breakdown.evidence_notes + ["ocr_alignment_confirmed"])),
                        }
                    )

            if is_strong_torn:
                torn_boost = round(min(0.99, breakdown.normalized_total + 0.06), 4)
                tier = "high" if torn_boost >= 0.72 else ("medium" if torn_boost >= 0.48 else "uncertain")
                breakdown = breakdown.model_copy(
                    update={
                        "normalized_total": torn_boost,
                        "confidence_tier": tier,
                        "evidence_notes": list(dict.fromkeys(breakdown.evidence_notes + ["torn_seam_priority"])),
                    }
                )

            # Downweight extreme (>100 deg) or consensus-violating (>45 deg when page OCR is aligned)
            # rotations that lack contour, structural line, or dual-OCR lock
            needs_rot_guard = abs(tf.relative_rotation_deg) > 100.0 or (
                has_page_ocr_consensus and not has_ocr and abs(tf.relative_rotation_deg) > 45.0
            )
            if needs_rot_guard:
                has_lock = any(
                    n.startswith(
                        (
                            "complementary_torn_contour",
                            "damaged_edge_partial_complement",
                            "structural_line_continuity",
                            "table_grid_line_continuity",
                            "ocr_alignment_confirmed",
                            "ocr_orientation_aligned",
                        )
                    )
                    for n in breakdown.evidence_notes
                )
                if not has_lock:
                    factor = 0.72 if abs(tf.relative_rotation_deg) > 100.0 else 0.78
                    note_tag = (
                        "unconfirmed_large_rotation_downweighted"
                        if abs(tf.relative_rotation_deg) > 100.0
                        else "consensus_orientation_deviation_downweighted"
                    )
                    penalized_total = round(breakdown.normalized_total * factor, 4)
                    tier = "high" if penalized_total >= 0.72 else ("medium" if penalized_total >= 0.48 else "uncertain")
                    breakdown = breakdown.model_copy(
                        update={
                            "normalized_total": penalized_total,
                            "confidence_tier": tier,
                            "evidence_notes": list(dict.fromkeys(breakdown.evidence_notes + [note_tag])),
                        }
                    )

            if breakdown.normalized_total < cfg.min_score_threshold:
                continue

            pair_candidates.append(
                CandidateMatchOutput(
                    fragment_a_id=frag_a.fragment_id,
                    fragment_b_id=frag_b.fragment_id,
                    fragment_a_code=frag_a.fragment_code,
                    fragment_b_code=frag_b.fragment_code,
                    rank_for_a=1,
                    edge_a_class=ep.seg_a.edge_class,
                    edge_b_class=ep.seg_b.edge_class,
                    score=breakdown.normalized_total,
                    score_breakdown=breakdown,
                    transform=tf,
                )
            )

        if pair_candidates:
            pair_candidates.sort(key=lambda c: c.score, reverse=True)
            top_c = pair_candidates[0]
            best_per_fragment_pair.append(top_c)
            # Also keep up to 1 alternative non-overlapping edge hypothesis on distinct segments for solver conflict resolution
            for alt_c in pair_candidates[1:]:
                if (
                    alt_c.transform.edge_a_index != top_c.transform.edge_a_index
                    and alt_c.transform.edge_b_index != top_c.transform.edge_b_index
                    and alt_c.score >= max(0.55, cfg.min_score_threshold, top_c.score * 0.90)
                ):
                    best_per_fragment_pair.append(alt_c)
                    break

    # Sort globally descending and retain up to top_k_per_fragment incidents per fragment (with room for alternate seams)
    best_per_fragment_pair.sort(key=lambda c: c.score, reverse=True)
    incident_counts: dict[str, int] = {}
    selected: list[CandidateMatchOutput] = []
    max_incident = cfg.top_k_per_fragment * 2

    for cand in best_per_fragment_pair:
        cnt_a = incident_counts.get(cand.fragment_a_id, 0)
        cnt_b = incident_counts.get(cand.fragment_b_id, 0)
        if cnt_a >= max_incident and cnt_b >= max_incident:
            continue
        incident_counts[cand.fragment_a_id] = cnt_a + 1
        incident_counts[cand.fragment_b_id] = cnt_b + 1
        selected.append(cand.model_copy(update={"rank_for_a": cnt_a + 1}))
        if len(selected) >= cfg.max_candidates_total:
            break

    elapsed_ms = round((time.perf_counter() - started) * 1000.0, 2)
    return MatchingRunResult(
        algorithm_version=MATCHING_VERSION,
        fragment_count=len(fragments),
        pairs_considered=len(grouped_pairs),
        pairs_filtered_out=filtered_out,
        candidates=selected,
        processing_ms=elapsed_ms,
    )
