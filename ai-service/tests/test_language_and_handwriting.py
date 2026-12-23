"""Tests for offline split-word/meaning matching, handwriting OCR helpers, and blank-scrap alignment."""

from __future__ import annotations

import math

import cv2
import numpy as np

from app.feature_extraction.models import (
    BoundaryEdgeSegment,
    EdgeFeatures,
    GeometryFeatures,
    LineAnchor,
    OcrResult,
    OcrTextBox,
    VisualFeatures,
)
from app.matching import MatchingConfig, run_pairwise_matching
from app.matching.edge_matching import compute_fast_edge_shape_score
from app.matching.language_matching import evaluate_split_word_and_meaning
from app.matching.models import FragmentMatchInput
from app.ocr.text_detection import _detect_small_skew_angle_deg, _enhance_handwriting_for_ocr
from app.rendering.contour_align import compute_ruled_line_phase_score, compute_seam_paper_tone_score


def _dummy_frag(
    frag_id: str,
    text: str,
    cx: float,
    cy: float,
    orient_deg: float = 0.0,
    anchors: list[LineAnchor] | None = None,
    sig: list[float] | None = None,
) -> FragmentMatchInput:
    seg = BoundaryEdgeSegment(
        segment_index=0,
        start_point=[0.0, 0.0],
        end_point=[0.0, 180.0],
        length_px=180.0,
        tangent_deg=90.0,
        curvature_mean=0.0,
        curvature_std=0.08,
        roughness=2.5,
        edge_class="irregular",
        edge_confidence=0.9,
        shape_signature=sig or [0.0, 0.04, 0.06, -0.02, -0.05, 0.0, 0.05, 0.02, -0.04, -0.06, -0.02, 0.0],
        near_edge_mean_rgb=[242.0, 242.0, 242.0],
        near_edge_gradient_energy=8.0,
    )
    box = OcrTextBox(
        text=text,
        confidence=0.92,
        box_polygon=[[cx - 40, cy - 10], [cx + 40, cy - 10], [cx + 40, cy + 10], [cx - 40, cy + 10]],
        center=[cx, cy],
        angle_deg=orient_deg,
        orientation_bucket=int(round(orient_deg / 90.0) * 90) % 360,
    )
    return FragmentMatchInput(
        fragment_id=frag_id,
        fragment_code=frag_id.upper(),
        edge_type="irregular",
        boundary_polygon=[[0.0, 0.0], [180.0, 0.0], [180.0, 180.0], [0.0, 180.0]],
        geometry=GeometryFeatures(
            area_px=32400.0,
            perimeter_px=720.0,
            width=180,
            height=180,
            aspect_ratio=1.0,
            centroid=[90.0, 90.0],
            bounding_box=[0, 0, 180, 180],
            convex_hull_area=32400.0,
            solidity=1.0,
            principal_orientation_deg=0.0,
            corner_count=4,
            corners=[[0.0, 0.0], [180.0, 0.0], [180.0, 180.0], [0.0, 180.0]],
            contour_points_count=64,
            curvature_mean=0.0,
            curvature_std=0.08,
            approx_straight_segments_count=2,
        ),
        edges=EdgeFeatures(
            overall_edge_class="irregular",
            straight_edge_ratio=0.2,
            irregular_edge_ratio=0.8,
            dominant_sides_count=4,
            segments=[seg],
        ),
        visual=VisualFeatures(
            rgb_histogram_24=[0.2] * 24,
            lab_mean=[90.0, 0.0, 0.0],
            lab_std=[5.0, 1.0, 1.0],
            dominant_colors_rgb=[[242, 242, 242]],
            gradient_orientation_hist_8=[0.125] * 8,
            texture_histogram_8=[0.125] * 8,
            texture_contrast=10.0,
            texture_entropy=1.0,
            keypoint_count=12,
            keypoint_spatial_quadrants=[0.25] * 4,
            table_line_count=len(anchors or []),
            horizontal_line_count=len(anchors or []),
            vertical_line_count=0,
            diagram_stroke_density=0.02,
            ink_coverage_ratio=0.10,
            photographic_region_ratio=0.0,
            line_continuity_anchors=anchors or [],
            content_type_hints=["handwritten"],
        ),
        ocr=OcrResult(
            ocr_available=True,
            engine_backend="rapidocr",
            script="latin",
            status="completed",
            dominant_orientation_deg=orient_deg,
            mean_confidence=0.92,
            box_count=1,
            boxes=[box],
            recognized_text=text,
            limitations="",
        ),
    )


def test_split_word_exact_fuzzy_custom_and_phrase_cues() -> None:
    # Exact split word: Ro + utes -> routes
    fa = _dummy_frag("fa", "Search Ro", 140.0, 90.0)
    fb = _dummy_frag("fb", "utes", 40.0, 90.0)
    bonus, notes = evaluate_split_word_and_meaning(fa, fb, 0.0, (0.0, 90.0), (180.0, 90.0))
    assert bonus >= 0.24
    assert "split_word_exact:routes" in notes

    # Fuzzy OCR typo split word: pe + rmition -> permission
    fa_f = _dummy_frag("faf", "location pe", 140.0, 90.0)
    fb_f = _dummy_frag("fbf", "rmition", 40.0, 90.0)
    bonus_f, notes_f = evaluate_split_word_and_meaning(fa_f, fb_f, 0.0, (0.0, 90.0), (180.0, 90.0))
    assert bonus_f >= 0.16
    assert any(n.startswith("split_word_fuzzy:permition->permission") for n in notes_f)

    # Custom word list (custom_words.txt): Ko + ba -> koba
    fa_c = _dummy_frag("fac", "Ko", 140.0, 90.0)
    fb_c = _dummy_frag("fbc", "ba", 40.0, 90.0)
    _, notes_c = evaluate_split_word_and_meaning(fa_c, fb_c, 0.0, (0.0, 90.0), (180.0, 90.0))
    assert "split_word_exact:koba" in notes_c

    # Phrase & bracket cues: from: ... to: ... and [ ... ]
    fa_p = _dummy_frag("fap", "from: Koba [no", 140.0, 90.0)
    fb_p = _dummy_frag("fbp", "to: Sola bus]", 40.0, 90.0)
    _, notes_p = evaluate_split_word_and_meaning(fa_p, fb_p, 0.0, (0.0, 90.0), (180.0, 90.0))
    assert "semantic_pair_cue:from_to" in notes_p
    assert "semantic_pair_cue:bracket_close" in notes_p

    # Conflicting OCR orientation yields zero bonus
    fb_rot = _dummy_frag("fbr", "utes", 40.0, 90.0, orient_deg=90.0)
    bonus_r, notes_r = evaluate_split_word_and_meaning(fa, fb_rot, 0.0, (0.0, 90.0), (180.0, 90.0))
    assert bonus_r == 0.0
    assert notes_r == []


def test_split_word_never_overrides_ruled_line_axis_conflict() -> None:
    horiz_lines = [LineAnchor(orientation="horizontal", x1=10.0, y1=30.0 + i * 28.0, x2=170.0, y2=30.0 + i * 28.0, length_px=160.0) for i in range(4)]
    diag_lines = [LineAnchor(orientation="horizontal", x1=20.0, y1=20.0 + i * 25.0, x2=110.0, y2=110.0 + i * 25.0, length_px=127.0) for i in range(4)]
    base_sig = [0.0, 0.04, 0.06, -0.02, -0.05, 0.0, 0.05, 0.02, -0.04, -0.06, -0.02, 0.0]
    fa = _dummy_frag("la", "Search Ro", 140.0, 90.0, anchors=horiz_lines, sig=base_sig)
    fb = _dummy_frag("lb", "utes", 40.0, 90.0, anchors=diag_lines, sig=[-v for v in reversed(base_sig)])
    # Place fa's matching edge on its right side and fb's on its left side so allow_rotation=False has zero overlap
    fa = fa.model_copy(
        update={
            "edges": fa.edges.model_copy(
                update={"segments": [fa.edges.segments[0].model_copy(update={"start_point": [180.0, 0.0], "end_point": [180.0, 180.0], "tangent_deg": 90.0})]}
            )
        }
    )
    fb = fb.model_copy(
        update={
            "edges": fb.edges.model_copy(
                update={"segments": [fb.edges.segments[0].model_copy(update={"start_point": [0.0, 180.0], "end_point": [0.0, 0.0], "tangent_deg": -90.0})]}
            )
        }
    )
    res = run_pairwise_matching([fa, fb], MatchingConfig(allow_rotation=False, min_score_threshold=0.05))
    conflicts = [c for c in res.candidates if "ruled_line_axis_conflict:" in " ".join(c.score_breakdown.evidence_notes)]
    assert len(conflicts) >= 1
    assert all(c.score < 0.55 for c in conflicts)


def test_handwriting_ocr_preprocessing_and_skew_detection() -> None:
    canvas = np.full((220, 340, 3), 232, dtype=np.uint8)
    # Faint ruled lines rotated 12 degrees + blue ink stroke
    ang = math.radians(12.0)
    for y0 in range(30, 200, 28):
        x1, y1 = 20, y0
        x2, y2 = int(20 + 280 * math.cos(ang)), int(y0 + 280 * math.sin(ang))
        cv2.line(canvas, (x1, y1), (x2, y2), (175, 178, 185), 2)
    cv2.putText(canvas, "Home", (90, 120), cv2.FONT_HERSHEY_SIMPLEX, 1.0, (145, 50, 40), 2)

    enh = _enhance_handwriting_for_ocr(canvas)
    assert enh.ndim == 3 and enh.shape[2] == 3
    assert enh.shape[0] >= canvas.shape[0]

    skew = _detect_small_skew_angle_deg(canvas)
    assert 9.0 <= skew <= 15.0


def test_blank_scrap_paper_tone_and_ruled_line_phase() -> None:
    # Periodic phase alignment modulo spacing=32px
    base_offs = np.array([32.0, 64.0, 96.0, 128.0])
    part_aligned = np.array([0.0, 32.0, 64.0])
    part_half_shift = np.array([16.0, 48.0, 80.0])
    assert compute_ruled_line_phase_score(base_offs, part_aligned, 32.0, 0.0, 200, 32) > 0.95
    assert compute_ruled_line_phase_score(base_offs, part_half_shift, 32.0, 0.0, 200, 0) < -0.90

    # Paper tone matching along contacting seam strip
    white_a = np.full((120, 120, 3), 240, dtype=np.uint8)
    white_b = np.full((120, 120, 3), 236, dtype=np.uint8)
    yellow_c = np.full((120, 120, 3), (120, 225, 245), dtype=np.uint8)  # BGR warm yellow sticky note
    m = np.ones((120, 120), dtype=bool)
    assert compute_seam_paper_tone_score(white_a, m, white_b, m, 120, 0) > 0.80
    assert compute_seam_paper_tone_score(white_a, m, yellow_c, m, 120, 0) < -0.20


def test_across_corner_subcurve_match_on_mixed_edges() -> None:
    # Shared wavy sub-curve embedded at shifted positions inside two mixed-class edges
    wave = [0.04, 0.08, 0.10, 0.06, -0.05, -0.09, -0.07, -0.02]
    sig_a = [0.0, 0.0] + wave + [0.0, 0.0]
    sig_b_aligned = [0.0, 0.0, 0.0, 0.0] + wave
    sig_b_raw = [-v for v in reversed(sig_b_aligned)]

    seg_a = BoundaryEdgeSegment(
        segment_index=0, start_point=[0.0, 0.0], end_point=[200.0, 0.0], length_px=200.0,
        tangent_deg=0.0, curvature_mean=0.0, curvature_std=0.06, roughness=2.8,
        edge_class="mixed", edge_confidence=0.9, shape_signature=sig_a,
        near_edge_mean_rgb=[240.0, 240.0, 240.0], near_edge_gradient_energy=5.0,
    )
    seg_b = seg_a.model_copy(update={"shape_signature": sig_b_raw})
    _, score, notes = compute_fast_edge_shape_score(seg_a, seg_b)
    assert "across_corner_subcurve_match" in notes or score >= 0.70


def test_single_low_conf_upside_down_ocr_does_not_veto_torn_seam() -> None:
    base_sig = [0.0, 0.04, 0.06, -0.02, -0.05, 0.0, 0.05, 0.02, -0.04, -0.06, -0.02, 0.0]
    horiz_lines = [LineAnchor(orientation="horizontal", x1=10.0, y1=30.0 + i * 28.0, x2=170.0, y2=30.0 + i * 28.0, length_px=160.0) for i in range(4)]
    fa = _dummy_frag("sa", "click on", 140.0, 90.0, orient_deg=0.0, anchors=horiz_lines, sig=base_sig)
    fb = _dummy_frag("sb", "noet", 40.0, 90.0, orient_deg=180.0, anchors=horiz_lines, sig=[-v for v in reversed(base_sig)])
    # Mark fb as single-box low-confidence (0.635) upside-down hallucination
    fb = fb.model_copy(
        update={
            "ocr": fb.ocr.model_copy(update={"box_count": 1, "mean_confidence": 0.635}),
            "edges": fb.edges.model_copy(
                update={"segments": [fb.edges.segments[0].model_copy(update={"start_point": [0.0, 180.0], "end_point": [0.0, 0.0], "tangent_deg": -90.0})]}
            ),
        }
    )
    fa = fa.model_copy(
        update={
            "edges": fa.edges.model_copy(
                update={"segments": [fa.edges.segments[0].model_copy(update={"start_point": [180.0, 0.0], "end_point": [180.0, 180.0], "tangent_deg": 90.0})]}
            ),
        }
    )
    res = run_pairwise_matching([fa, fb], MatchingConfig(allow_rotation=False, min_score_threshold=0.05))
    assert len(res.candidates) >= 1
    top = res.candidates[0]
    assert "ocr_rotation_conflict_penalized" not in " ".join(top.score_breakdown.evidence_notes)
    assert top.score >= 0.72
