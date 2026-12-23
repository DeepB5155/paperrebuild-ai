"""OCR/text baseline continuation and orientation compatibility (evidence only)."""

from __future__ import annotations

import numpy as np

from app.matching.candidate_filter import wrap_angle_deg
from app.matching.edge_matching import transform_points
from app.matching.language_matching import evaluate_split_word_and_meaning
from app.matching.models import FragmentMatchInput


def evaluate_ocr_continuity(
    frag_a: FragmentMatchInput,
    frag_b: FragmentMatchInput,
    rotation_deg: float,
    anchor_b: tuple[float, float],
    anchor_a: tuple[float, float],
) -> tuple[float | None, list[str]]:
    """Return OCR continuity score [0..1] ONLY when both fragments have reliable OCR detections.

    Returns None when OCR is missing/disabled/failed on either side so missing OCR does not penalize
    the candidate pair's normalized score.
    """
    ocr_a, ocr_b = frag_a.ocr, frag_b.ocr
    if (
        ocr_a is None
        or ocr_b is None
        or ocr_a.status != "completed"
        or ocr_b.status != "completed"
        or ocr_a.box_count == 0
        or ocr_b.box_count == 0
        or not ocr_a.boxes
        or not ocr_b.boxes
    ):
        return None, []

    def _is_reliable(o) -> bool:
        return (o.box_count >= 2 and o.mean_confidence >= 0.58) or (o.box_count == 1 and o.mean_confidence >= 0.85)

    if not _is_reliable(ocr_a) or not _is_reliable(ocr_b):
        return None, []

    notes: list[str] = []

    # 1. Compare text baseline orientations after applying candidate rotation to B
    transformed_b_orient = wrap_angle_deg(ocr_b.dominant_orientation_deg + rotation_deg)
    orient_diff = abs(wrap_angle_deg(ocr_a.dominant_orientation_deg - transformed_b_orient))
    orient_sim = float(np.exp(-((orient_diff / 18.0) ** 2)))

    # 2. Check collinear baseline alignment of OCR text lines across the seam
    centers_a = [box.center for box in ocr_a.boxes]
    centers_b = [box.center for box in ocr_b.boxes]
    tf_centers_b = transform_points(centers_b, rotation_deg, anchor_b, anchor_a)

    rad_text = np.radians(ocr_a.dominant_orientation_deg)
    # Normal vector perpendicular to the text baseline
    text_normal = np.array([-np.sin(rad_text), np.cos(rad_text)], dtype=np.float64)

    min_baseline_offset = float("inf")
    for ca in centers_a:
        pa = np.asarray(ca, dtype=np.float64)
        for cb in tf_centers_b:
            perp_offset = abs(float(np.dot(cb - pa, text_normal)))
            along_dist = float(np.linalg.norm(cb - pa))
            # Collinear baseline continuation within normal paper line spacing
            if along_dist < 420.0:
                min_baseline_offset = min(min_baseline_offset, perp_offset)

    if min_baseline_offset <= 22.0:
        baseline_sim = float(np.clip(1.0 - (min_baseline_offset / 28.0), 0.3, 1.0))
        notes.append(f"collinear_ocr_baseline_offset:{min_baseline_offset:.1f}px")
    else:
        baseline_sim = 0.25

    conf_weight = min(1.0, 0.5 + 0.5 * min(ocr_a.mean_confidence, ocr_b.mean_confidence))
    score = float(np.clip((0.55 * orient_sim + 0.45 * baseline_sim) * conf_weight, 0.0, 1.0))
    if orient_diff <= 12.0:
        notes.append(f"ocr_orientation_aligned:{orient_diff:.1f}deg")
    else:
        notes.append(f"ocr_orientation_mismatch:{orient_diff:.1f}deg")

    # 3. Offline split-word & paired-phrase meaning evidence across aligned baselines
    lang_bonus, lang_notes = evaluate_split_word_and_meaning(
        frag_a, frag_b, rotation_deg, anchor_b, anchor_a
    )
    if lang_bonus > 0.0:
        score = float(np.clip(score + lang_bonus, 0.0, 1.0))
        notes.extend(lang_notes)

    return round(score, 4), notes
