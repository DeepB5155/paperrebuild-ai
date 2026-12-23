"""Tests and benchmark verification for Phase 9 pairwise candidate matching."""

from __future__ import annotations

import io

import cv2
from fastapi.testclient import TestClient
import numpy as np
from PIL import Image, ImageDraw, ImageFont

from app.feature_extraction import extract_fragment_features
from app.main import app
from app.matching import BenchmarkSample, MatchingConfig, evaluate_benchmark, run_pairwise_matching
from app.matching.models import FragmentMatchInput


def _extract_to_match_input(frag_id: str, code: str, rgb: np.ndarray, mask: np.ndarray, ocr_enabled: bool = True) -> FragmentMatchInput:
    rgba = np.dstack([rgb, mask])
    b_img, b_mask = io.BytesIO(), io.BytesIO()
    Image.fromarray(rgba).save(b_img, format="PNG")
    Image.fromarray(mask).save(b_mask, format="PNG")
    out = extract_fragment_features(frag_id, code, b_img.getvalue(), b_mask.getvalue(), ocr_enabled=ocr_enabled)
    return FragmentMatchInput(
        fragment_id=frag_id,
        fragment_code=code,
        edge_type=out.report.edges.overall_edge_class,
        boundary_polygon=out.report.geometry.corners,
        geometry=out.report.geometry,
        edges=out.report.edges,
        visual=out.report.visual,
        ocr=out.report.ocr,
    )


def _make_torn_pair_rotated(angle_rot_90: bool = True) -> list[FragmentMatchInput]:
    """Synthesize a page torn cleanly along a wavy seam into Left + Right (optionally rotated 90 deg), plus a decoy."""
    h, w = 240, 360
    sheet = np.full((h, w, 3), 240, dtype=np.uint8)
    for y in range(40, 210, 35):
        cv2.line(sheet, (30, y), (330, y), (30, 35, 42), 3)

    ys = np.arange(h)
    seam_x = (180 + 18 * np.sin(ys / 18.0)).astype(int)

    mask_l = np.zeros((h, w), dtype=np.uint8)
    mask_r = np.zeros((h, w), dtype=np.uint8)
    for y in range(10, h - 10):
        mask_l[y, 20 : seam_x[y]] = 255
        mask_r[y, seam_x[y] : w - 20] = 255

    # Crop each tightly around its bounding box (simulating real segmented cutouts!)
    def tight_crop(rgb: np.ndarray, m: np.ndarray, rot90: bool = False) -> tuple[np.ndarray, np.ndarray]:
        y_i, x_i = np.where(m > 0)
        x0, x1 = max(0, int(x_i.min()) - 4), min(w, int(x_i.max()) + 5)
        y0, y1 = max(0, int(y_i.min()) - 4), min(h, int(y_i.max()) + 5)
        cr, cm = rgb[y0:y1, x0:x1].copy(), m[y0:y1, x0:x1].copy()
        if rot90:
            cr = cv2.rotate(cr, cv2.ROTATE_90_CLOCKWISE)
            cm = cv2.rotate(cm, cv2.ROTATE_90_CLOCKWISE)
        return cr, cm

    l_rgb, l_m = tight_crop(sheet, mask_l, False)
    r_rgb, r_m = tight_crop(sheet, mask_r, angle_rot_90)

    # Decoy: dark green photographic/unrelated sheet of different color and no complementary tear
    decoy_rgb = np.full((220, 170, 3), [65, 130, 85], dtype=np.uint8)
    decoy_m = np.full((220, 170), 255, dtype=np.uint8)

    return [
        _extract_to_match_input("left", "P01-F0001", l_rgb, l_m, ocr_enabled=False),
        _extract_to_match_input("right", "P01-F0002", r_rgb, r_m, ocr_enabled=False),
        _extract_to_match_input("decoy", "P01-F0003", decoy_rgb, decoy_m, ocr_enabled=False),
    ]


def _make_straight_ocr_and_table_pair() -> list[FragmentMatchInput]:
    """Create two straight-cut halves sharing printed text + table lines, plus a blank decoy."""
    h, w = 220, 440
    sheet = np.full((h, w, 3), 242, dtype=np.uint8)
    img = Image.fromarray(sheet)
    draw = ImageDraw.Draw(img)
    try:
        font = ImageFont.truetype("arial.ttf", 30)
    except Exception:
        font = ImageFont.load_default(size=28) if hasattr(ImageFont, "load_default") else ImageFont.load_default()
    draw.text((30, 60), "SECTION ALPHA REPORT", fill=(20, 20, 20), font=font)
    arr = np.array(img, dtype=np.uint8)
    cv2.line(arr, (25, 135), (415, 135), (20, 20, 20), 4)
    cv2.line(arr, (25, 175), (415, 175), (20, 20, 20), 4)

    left_rgb, right_rgb = arr[:, :220].copy(), arr[:, 220:].copy()
    mask_half = np.full((h, 220), 255, dtype=np.uint8)

    # Identical size decoy with contrasting dark background & no horizontal table lines
    decoy_rgb = np.full((h, 220, 3), [55, 65, 90], dtype=np.uint8)
    decoy_mask = np.full((h, 220), 255, dtype=np.uint8)

    return [
        _extract_to_match_input("txt_l", "P02-F0001", left_rgb, mask_half, ocr_enabled=True),
        _extract_to_match_input("txt_r", "P02-F0002", right_rgb, mask_half, ocr_enabled=True),
        _extract_to_match_input("txt_decoy", "P02-F0003", decoy_rgb, decoy_mask, ocr_enabled=True),
    ]


def test_complementary_torn_pair_and_missing_ocr_not_penalized() -> None:
    fragments = _make_torn_pair_rotated(angle_rot_90=True)
    res = run_pairwise_matching(fragments, MatchingConfig(allow_rotation=True, top_k_per_fragment=5))

    assert len(res.candidates) >= 1
    top = res.candidates[0]
    pair_ids = {top.fragment_a_id, top.fragment_b_id}
    assert pair_ids == {"left", "right"}
    assert "ocr" in top.score_breakdown.unavailable_signals
    assert top.score >= 0.65
    # Verify normalized denominator did not penalize score for missing OCR
    assert abs(sum(top.score_breakdown.weights_used.values()) - 0.85) < 1e-4


def test_precision_and_recall_benchmark_on_labeled_examples() -> None:
    sample1 = BenchmarkSample(
        name="torn_rotated_seam",
        fragments=_make_torn_pair_rotated(angle_rot_90=True),
        ground_truth_pairs={("left", "right")},
    )
    sample2 = BenchmarkSample(
        name="straight_ocr_table_seam",
        fragments=_make_straight_ocr_and_table_pair(),
        ground_truth_pairs={("txt_l", "txt_r")},
    )

    report = evaluate_benchmark([sample1, sample2], k=2)
    assert report.sample_count == 2
    assert report.precision_at_1 == 1.0
    assert report.recall_at_k == 1.0
    assert report.mean_reciprocal_rank == 1.0


def test_matching_api_endpoint_and_scale_guard() -> None:
    fragments = _make_torn_pair_rotated(angle_rot_90=False)
    client = TestClient(app)
    resp = client.post(
        "/api/v1/matching/run",
        json={
            "fragments": [f.model_dump(mode="json") for f in fragments],
            "config": {"top_k_per_fragment": 3, "allow_rotation": False},
        },
    )
    assert resp.status_code == 200
    body = resp.json()
    assert body["algorithm_version"] == "1.0.0"
    assert len(body["candidates"]) >= 1
    assert {body["candidates"][0]["fragment_a_id"], body["candidates"][0]["fragment_b_id"]} == {"left", "right"}


def test_matching_regression_guards_straight_damaged_and_ocr_flip() -> None:
    import numpy as np
    from app.feature_extraction.models import BoundaryEdgeSegment, OcrResult
    from app.matching.edge_matching import compute_fast_edge_shape_score, prepare_fragment_cache
    from app.restoration_content.edge_matching_damaged import compute_damaged_edge_complement_score

    # 1. Flat/short micro-segments must not trigger damaged_edge_partial_complement
    short_seg_a = BoundaryEdgeSegment(
        segment_index=0,
        start_point=[0.0, 0.0],
        end_point=[0.0, 18.0],
        length_px=18.0,
        tangent_deg=90.0,
        curvature_mean=0.0,
        curvature_std=0.05,
        roughness=0.9,
        edge_class="irregular",
        edge_confidence=0.85,
        shape_signature=[0.0, 0.04, 0.06, 0.06, 0.04, 0.0],
        near_edge_mean_rgb=[245.0, 245.0, 245.0],
        near_edge_gradient_energy=5.0,
    )
    short_seg_b = BoundaryEdgeSegment(
        segment_index=1,
        start_point=[0.0, 18.0],
        end_point=[0.0, 0.0],
        length_px=18.0,
        tangent_deg=-90.0,
        curvature_mean=0.0,
        curvature_std=0.05,
        roughness=0.9,
        edge_class="irregular",
        edge_confidence=0.85,
        shape_signature=[0.0, -0.04, -0.06, -0.06, -0.04, 0.0],
        near_edge_mean_rgb=[245.0, 245.0, 245.0],
        near_edge_gradient_energy=5.0,
    )
    sig_a = np.asarray(short_seg_a.shape_signature, dtype=np.float64)
    sig_b_rev = -np.asarray(short_seg_b.shape_signature[::-1], dtype=np.float64)
    dmg_score, dmg_notes = compute_damaged_edge_complement_score(short_seg_a, short_seg_b, sig_a, sig_b_rev)
    assert dmg_score == 0.0
    assert dmg_notes == []

    # 2. Smooth straight outer borders on torn pieces get ambiguous cap below torn interior seams
    straight_seg = BoundaryEdgeSegment(
        segment_index=0,
        start_point=[0.0, 0.0],
        end_point=[200.0, 0.0],
        length_px=200.0,
        tangent_deg=0.0,
        curvature_mean=0.0,
        curvature_std=0.0,
        roughness=0.5,
        edge_class="straight",
        edge_confidence=0.95,
        shape_signature=[0.0] * 16,
        near_edge_mean_rgb=[245.0, 245.0, 245.0],
        near_edge_gradient_energy=2.0,
    )
    fragments = _make_torn_pair_rotated(angle_rot_90=False)
    cache_irregular = prepare_fragment_cache(fragments[0])
    _, outer_edge_score, outer_notes = compute_fast_edge_shape_score(
        straight_seg,
        straight_seg,
        cache_a=cache_irregular,
        cache_b=cache_irregular,
    )
    assert "straight_outer_margin_ambiguous" in outer_notes
    assert outer_edge_score <= 0.60

    # 3. Reliable OCR orientation conflict (180 deg) must be heavily penalized vs aligned match
    a_frag, b_frag = fragments[0], fragments[1]
    a_with_ocr = a_frag.model_copy(
        update={
            "ocr": OcrResult(
                ocr_available=True,
                engine_backend="paddleocr",
                script="latin",
                status="completed",
                dominant_orientation_deg=0.0,
                mean_confidence=0.90,
                box_count=1,
                boxes=[],
                recognized_text="TEST",
                limitations="",
            )
        }
    )
    # Force b_frag's OCR upside down relative to upright aligned seam (rot ~ 0 deg)
    b_flipped_ocr = b_frag.model_copy(
        update={
            "ocr": OcrResult(
                ocr_available=True,
                engine_backend="paddleocr",
                script="latin",
                status="completed",
                dominant_orientation_deg=180.0,
                mean_confidence=0.90,
                box_count=1,
                boxes=[],
                recognized_text="TEST",
                limitations="",
            )
        }
    )
    flipped_res = run_pairwise_matching(
        [a_with_ocr, b_flipped_ocr],
        MatchingConfig(allow_rotation=True, min_score_threshold=0.10),
    )
    matching_seams = [
        c for c in flipped_res.candidates if "ocr_rotation_conflict_penalized" in " ".join(c.score_breakdown.evidence_notes)
    ]
    assert len(matching_seams) >= 1
    assert matching_seams[0].score < 0.55


def test_flat_straight_segments_skip_rough_cut_and_ruled_line_conflict() -> None:
    from app.feature_extraction.models import BoundaryEdgeSegment, LineAnchor
    from app.matching.edge_matching import compute_fast_edge_shape_score, prepare_fragment_cache

    # 1. Flat straight segments (tiny amplitude) must not earn rough_cut_contour_compared
    flat_seg = BoundaryEdgeSegment(
        segment_index=0,
        start_point=[0.0, 0.0],
        end_point=[200.0, 0.0],
        length_px=200.0,
        tangent_deg=0.0,
        curvature_mean=0.0,
        curvature_std=0.002,
        roughness=1.2,
        edge_class="straight",
        edge_confidence=0.95,
        shape_signature=[0.002] * 16,
        near_edge_mean_rgb=[245.0, 245.0, 245.0],
        near_edge_gradient_energy=2.0,
    )
    _, _, flat_notes = compute_fast_edge_shape_score(flat_seg, flat_seg)
    assert "rough_cut_contour_compared" not in flat_notes

    # 2. Gentle complementary tear labeled 'straight' vs 'mixed' preserves match when wave RMS >= 0.015 & cos >= 0.45
    gentle_sig = [0.0, 0.015, 0.025, 0.032, 0.028, 0.020, 0.010, -0.012, -0.024, -0.030, -0.022, 0.0]
    fragments = _make_torn_pair_rotated(angle_rot_90=False)
    gentle_a = flat_seg.model_copy(
        update={"segment_index": 0, "edge_class": "straight", "roughness": 2.4, "shape_signature": gentle_sig}
    )
    gentle_b = flat_seg.model_copy(
        update={
            "segment_index": 0,
            "edge_class": "mixed",
            "roughness": 2.4,
            "shape_signature": [-v for v in reversed(gentle_sig)],
        }
    )
    frag_a_gentle = fragments[0].model_copy(
        update={"edges": fragments[0].edges.model_copy(update={"segments": [gentle_a] + list(fragments[0].edges.segments[1:])})}
    )
    frag_b_gentle = fragments[1].model_copy(
        update={"edges": fragments[1].edges.model_copy(update={"segments": [gentle_b] + list(fragments[1].edges.segments[1:])})}
    )
    _, gentle_score, gentle_notes = compute_fast_edge_shape_score(
        gentle_a,
        gentle_b,
        cache_a=prepare_fragment_cache(frag_a_gentle),
        cache_b=prepare_fragment_cache(frag_b_gentle),
    )
    assert "straight_outer_margin_ambiguous" not in gentle_notes
    assert gentle_score >= 0.70

    # 3. Structural ruled-line axis conflict (> 14 deg) penalizes matching & strips torn_seam_priority
    a_frag, b_frag = fragments[0], fragments[1]
    diag_lines = [
        LineAnchor(
            orientation="horizontal",
            x1=20.0,
            y1=40.0 + i * 25.0,
            x2=100.0,
            y2=120.0 + i * 25.0,
            length_px=113.1,
        )
        for i in range(4)
    ]
    b_diag_lines = b_frag.model_copy(
        update={
            "visual": b_frag.visual.model_copy(update={"line_continuity_anchors": diag_lines}),
        }
    )
    res = run_pairwise_matching(
        [a_frag, b_diag_lines],
        MatchingConfig(allow_rotation=False, min_score_threshold=0.05),
    )
    conflict_cands = [
        c for c in res.candidates if "ruled_line_axis_conflict:" in " ".join(c.score_breakdown.evidence_notes)
    ]
    assert len(conflict_cands) >= 1
    assert all(c.score < 0.55 for c in conflict_cands)
    assert all("torn_seam_priority" not in c.score_breakdown.evidence_notes for c in conflict_cands)
