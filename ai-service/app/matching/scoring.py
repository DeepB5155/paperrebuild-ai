"""Transparent normalized candidate score computation over available signals."""

from __future__ import annotations

from typing import Literal

from app.matching.models import MatchingWeights, ScoreBreakdown

EXPERIMENTAL_WEIGHTS_NOTE = (
    "Experimental configurable baseline weights only (Spec 14.2); unavailable signals such as "
    "missing OCR are excluded from the denominator rather than penalized as zero."
)


def compute_normalized_score(
    weights: MatchingWeights,
    geometry_score: float | None,
    edge_score: float | None,
    visual_score: float | None,
    ocr_score: float | None,
    color_score: float | None,
    evidence_notes: list[str],
) -> ScoreBreakdown:
    """Compute weighted normalized score strictly across non-null available signals."""
    components: list[tuple[str, float | None, float]] = [
        ("geometry", geometry_score, weights.geometry),
        ("edge", edge_score, weights.edge),
        ("visual", visual_score, weights.visual),
        ("ocr", ocr_score, weights.ocr),
        ("color", color_score, weights.color),
    ]

    weighted_sum = 0.0
    weight_denom = 0.0
    available: list[str] = []
    unavailable: list[str] = []
    weights_used: dict[str, float] = {}

    for name, val, w in components:
        if val is None or w <= 0.0:
            unavailable.append(name)
            continue
        available.append(name)
        weights_used[name] = round(w, 4)
        weighted_sum += w * val
        weight_denom += w

    total = round(weighted_sum / weight_denom, 4) if weight_denom > 1e-9 else 0.0

    tier: Literal["high", "medium", "uncertain"]
    if total >= 0.72:
        tier = "high"
    elif total >= 0.48:
        tier = "medium"
    else:
        tier = "uncertain"

    return ScoreBreakdown(
        geometry_score=geometry_score,
        edge_score=edge_score,
        visual_score=visual_score,
        ocr_score=ocr_score,
        color_score=color_score,
        available_signals=available,
        unavailable_signals=unavailable,
        weights_used=weights_used,
        weights_experimental_note=EXPERIMENTAL_WEIGHTS_NOTE,
        normalized_total=total,
        confidence_tier=tier,
        evidence_notes=list(dict.fromkeys(evidence_notes)),
    )
