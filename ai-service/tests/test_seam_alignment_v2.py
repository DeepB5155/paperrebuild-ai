"""General unit tests for Seam Alignment v2 (margins, line phase, ink rays, pocket penalty, beam stitch)."""

from __future__ import annotations

import cv2
import numpy as np

from app.rendering.contour_align import (
    _classify_oriented_outer_sides,
    _detect_left_margin_cue,
    _extract_ink_rays,
    _score_ink_rays,
    _score_text_baseline_corr,
    extract_surface_features,
    find_best_attachment_fft_icp,
)
from app.rendering.seamless import SeamLayer, stitch_component_composites, stitch_multiseed_region_growing


def _make_ruled_sheet_rgba(w: int = 280, h: int = 220, spacing: int = 28) -> np.ndarray:
    """Create a clean ruled white sheet with blue diagonal X strokes and left bullets."""
    rgb = np.full((h, w, 3), 245, dtype=np.uint8)
    # Horizontal ruled gray lines
    for y in range(28, h - 16, spacing):
        cv2.line(rgb, (4, y), (w - 4, y), (170, 175, 185), 1, cv2.LINE_AA)
    # Left-side bullet column + simulated text strokes indented from straight left margin
    for row_idx, y in enumerate(range(46, h - 22, spacing)):
        if row_idx % 2 == 0:
            cv2.circle(rgb, (24, y - 4), 3, (40, 50, 110), -1)
        else:
            cv2.line(rgb, (20, y - 4), (30, y - 4), (40, 50, 110), 2)
        cv2.line(rgb, (42, y - 4), (w - 28, y - 4), (45, 55, 120), 2)
    # Strong blue diagonal X crossing the entire page
    cv2.line(rgb, (48, 32), (w - 36, h - 28), (55, 70, 200), 3, cv2.LINE_AA)
    cv2.line(rgb, (w - 36, 32), (48, h - 28), (55, 70, 200), 3, cv2.LINE_AA)
    alpha = np.full((h, w), 255, dtype=np.uint8)
    return np.dstack([rgb, alpha])


def _split_jagged_vertical(sheet: np.ndarray, mid_x: int = 140, amp: int = 14) -> tuple[np.ndarray, np.ndarray]:
    """Tear an RGBA sheet vertically along a jagged wave curve into two tight-cropped pieces."""
    h, w = sheet.shape[:2]
    ys = np.arange(h, dtype=np.float64)
    cut_x = mid_x + (amp * np.sin(2.0 * np.pi * ys / 95.0) + (amp * 0.45) * np.sin(2.0 * np.pi * ys / 37.0)).astype(np.int32)
    left_mask = np.zeros((h, w), dtype=bool)
    right_mask = np.zeros((h, w), dtype=bool)
    for y in range(h):
        cx = max(20, min(w - 20, int(cut_x[y])))
        left_mask[y, :cx] = True
        right_mask[y, cx:] = True

    def _crop(mask: np.ndarray) -> np.ndarray:
        out = sheet.copy()
        out[:, :, 3] = np.where(mask, out[:, :, 3], np.uint8(0))
        y_i, x_i = np.where(out[:, :, 3] > 0)
        return out[y_i.min() : y_i.max() + 1, x_i.min() : x_i.max() + 1].copy()

    return _crop(left_mask), _crop(right_mask)


def test_left_margin_bullet_column_detected_and_protected() -> None:
    """Straight left margin with indented bullets triggers left_margin_cue."""
    sheet = _make_ruled_sheet_rgba(280, 220)
    left_piece, _ = _split_jagged_vertical(sheet, mid_x=150, amp=12)
    bgr = cv2.cvtColor(left_piece[:, :, :3], cv2.COLOR_RGB2BGR)
    fg = left_piece[:, :, 3] > 0
    feat = extract_surface_features(bgr, fg, extract_rays=True)

    assert feat.left_outer_rim_mask is not None
    assert np.count_nonzero(feat.left_outer_rim_mask) > 40
    assert feat.has_left_margin_cue is True


def test_diagonal_blue_ink_rays_match_collinearly_across_tear() -> None:
    """Diagonal blue X rays crossing a jagged tear align with matched_count >= 1 and 0 misses."""
    sheet = _make_ruled_sheet_rgba(280, 220)
    left_p, right_p = _split_jagged_vertical(sheet, mid_x=140, amp=14)
    lbgr = cv2.cvtColor(left_p[:, :, :3], cv2.COLOR_RGB2BGR)
    rbgr = cv2.cvtColor(right_p[:, :, :3], cv2.COLOR_RGB2BGR)
    lf = extract_surface_features(lbgr, left_p[:, :, 3] > 0, extract_rays=True)
    rf = extract_surface_features(rbgr, right_p[:, :, 3] > 0, extract_rays=True)

    assert len(lf.ink_rays) >= 1
    assert len(rf.ink_rays) >= 1

    match = find_best_attachment_fft_icp(
        left_p, right_p, orient_prealigned=True, base_orient_deg=0.0, part_orient_deg=0.0, max_ov_ratio=0.025
    )
    assert match is not None
    _rot, rdx, rdy, _sc, metrics = match
    assert abs(rdy) <= 10
    assert rdx > 60  # right piece attaches on the RIGHT, not on the left margin!
    assert metrics["line_phase_score"] > 0.75
    assert metrics["ray_hits"] >= 1
    assert metrics["margin_penalty"] == 0.0


def test_text_baseline_correlation_rewards_aligned_rows() -> None:
    """Text row density correlates strongly when rows align and drops when shifted half a row."""
    h, w = 160, 120
    a = np.zeros((h, w), dtype=bool)
    b = np.zeros((h, w), dtype=bool)
    for y in range(20, h - 10, 28):
        a[y : y + 8, 80:115] = True
        b[y : y + 8, 5:45] = True

    aligned = _score_text_baseline_corr(a, b, rel_dx=118, rel_dy=0)
    shifted = _score_text_baseline_corr(a, b, rel_dx=118, rel_dy=14)
    assert aligned > 0.80
    assert aligned > shifted + 0.50


def test_beam_stitch_reassembles_four_torn_quadrants_with_v2_metrics() -> None:
    """4-piece ruled sheet with diagonal X strokes stitches into one compact rectangle with v2 metrics."""
    sheet = _make_ruled_sheet_rgba(320, 240)
    left_h, right_h = _split_jagged_vertical(sheet, mid_x=160, amp=12)

    def _split_h(part: np.ndarray, mid_y: int = 120) -> tuple[np.ndarray, np.ndarray]:
        h, w = part.shape[:2]
        xs = np.arange(w, dtype=np.float64)
        cut_y = mid_y + (9.0 * np.sin(2.0 * np.pi * xs / 85.0)).astype(np.int32)
        top_m = np.zeros((h, w), dtype=bool)
        bot_m = np.zeros((h, w), dtype=bool)
        for x in range(w):
            cy = max(20, min(h - 20, int(cut_y[x])))
            top_m[:cy, x] = True
            bot_m[cy:, x] = True

        def _crop(mask: np.ndarray) -> np.ndarray:
            out = part.copy()
            out[:, :, 3] = np.where(mask, out[:, :, 3], np.uint8(0))
            yi, xi = np.where(out[:, :, 3] > 0)
            return out[yi.min() : yi.max() + 1, xi.min() : xi.max() + 1].copy()

        return _crop(top_m), _crop(bot_m)

    tl, bl = _split_h(left_h, 120)
    tr, br = _split_h(right_h, 120)

    clusters = []
    for idx, piece in enumerate([tl, br, tr, bl]):
        ph, pw = piece.shape[:2]
        canvas_bgr = np.zeros((240, 320, 3), dtype=np.uint8)
        canvas_mask = np.zeros((240, 320), dtype=bool)
        canvas_bgr[:ph, :pw] = cv2.cvtColor(piece[:, :, :3], cv2.COLOR_RGB2BGR)
        canvas_mask[:ph, :pw] = piece[:, :, 3] > 0
        clusters.append((f"C{idx + 1:02d}", [SeamLayer(f"f{idx}", canvas_bgr, canvas_mask, False)], 0.0))

    frames: list[tuple[str, str, str, bytes, dict[str, float]]] = []
    merged = stitch_component_composites(clusters, 320, 240, step_frames=frames)
    mh, mw = merged.shape[:2]
    fg_ratio = float(np.count_nonzero(merged[:, :, 3] > 0)) / float(max(1, mh * mw))

    assert fg_ratio > 0.78
    assert abs(mw - 320) < 40
    assert abs(mh - 240) < 40
    merge_frames = [f for f in frames if f[0] == "merge_step"]
    assert len(merge_frames) == 3
    for _st, _title, _desc, _png, metrics in merge_frames:
        assert "line_phase_score" in metrics
        assert "ray_hits" in metrics
        assert "pocket_px" in metrics
        assert "margin_penalty" in metrics


def test_multiseed_region_growing_handles_mixed_written_and_blank_pieces() -> None:
    """Option B grows from cue-rich anchors, attaches written pieces before blank scraps, and logs replay steps."""
    # Top 2 rows have bullets + text + diagonal X; bottom row is mostly blank ruled scraps
    w, h = 300, 270
    rgb = np.full((h, w, 3), 245, dtype=np.uint8)
    for y in range(28, h - 12, 28):
        cv2.line(rgb, (4, y), (w - 4, y), (170, 175, 185), 1, cv2.LINE_AA)
    for r, y in enumerate(range(46, 150, 28)):
        cv2.circle(rgb, (22, y - 4), 3, (40, 50, 110), -1)
        cv2.line(rgb, (40, y - 4), (w - 28, y - 4), (45, 55, 120), 2)
    cv2.line(rgb, (40, 32), (w - 30, 185), (55, 70, 200), 3, cv2.LINE_AA)
    cv2.line(rgb, (w - 30, 32), (40, 185), (55, 70, 200), 3, cv2.LINE_AA)
    sheet = np.dstack([rgb, np.full((h, w), 255, dtype=np.uint8)])

    left_h, right_h = _split_jagged_vertical(sheet, mid_x=150, amp=12)

    def _split_3_rows(part: np.ndarray) -> list[np.ndarray]:
        ph, pw = part.shape[:2]
        out: list[np.ndarray] = []
        cuts = [0, ph // 3, (2 * ph) // 3, ph]
        xs = np.arange(pw, dtype=np.float64)
        for ri in range(3):
            y_top = np.zeros(pw, dtype=np.int32) if ri == 0 else np.clip(cuts[ri] + (7.0 * np.sin(2.0 * np.pi * xs / 80.0 + ri)).astype(np.int32), 10, ph - 10)
            y_bot = np.full(pw, ph, dtype=np.int32) if ri == 2 else np.clip(cuts[ri + 1] + (7.0 * np.sin(2.0 * np.pi * xs / 80.0 + ri + 1)).astype(np.int32), 10, ph - 10)
            mask = np.zeros((ph, pw), dtype=bool)
            for x in range(pw):
                if y_bot[x] > y_top[x]:
                    mask[y_top[x] : y_bot[x], x] = True
            p = part.copy()
            p[:, :, 3] = np.where(mask, p[:, :, 3], np.uint8(0))
            yi, xi = np.where(p[:, :, 3] > 0)
            out.append(p[yi.min() : yi.max() + 1, xi.min() : xi.max() + 1].copy())
        return out

    raw_pieces = _split_3_rows(left_h) + _split_3_rows(right_h)
    raw_items: list[tuple[str, list[SeamLayer], float | None]] = []
    # Blank bottom pieces (indices 2 and 5) have orient=None; written pieces have orient=0.0
    for idx, piece in enumerate(raw_pieces):
        ph, pw = piece.shape[:2]
        cb = np.zeros((h, w, 3), dtype=np.uint8)
        cm = np.zeros((h, w), dtype=bool)
        cb[:ph, :pw] = cv2.cvtColor(piece[:, :, :3], cv2.COLOR_RGB2BGR)
        cm[:ph, :pw] = piece[:, :, 3] > 0
        orient = None if idx in (2, 5) else 0.0
        raw_items.append((f"P{idx + 1}", [SeamLayer(f"f{idx}", cb, cm, False)], orient))

    frames: list[tuple[str, str, str, bytes, dict[str, float]]] = []
    merged = stitch_multiseed_region_growing(raw_items, w, h, step_frames=frames)
    mh, mw = merged.shape[:2]
    fg_ratio = float(np.count_nonzero(merged[:, :, 3] > 0)) / float(max(1, mh * mw))

    assert fg_ratio > 0.72
    assert any(st == "clusters_initial" for st, *_ in frames)
    assert any(title.startswith("Seed Anchor:") for _st, title, *_ in frames)
    step_titles = [title for _st, title, *_ in frames if title.startswith("Step ")]
    assert len(step_titles) == 5

