"""Precision@K / Recall@K benchmark harness for evaluating pairwise matching on labeled pairs."""

from __future__ import annotations

from dataclasses import dataclass

from app.matching.models import FragmentMatchInput, MatchingConfig
from app.matching.pipeline import run_pairwise_matching


@dataclass(frozen=True)
class BenchmarkSample:
    """One labeled page of fragments with known true adjacent pairs."""

    name: str
    fragments: list[FragmentMatchInput]
    ground_truth_pairs: set[tuple[str, str]]


@dataclass(frozen=True)
class BenchmarkReport:
    """Measured precision, recall, MRR, and false-join metrics across labeled samples."""

    sample_count: int
    top_k: int
    precision_at_1: float
    precision_at_k: float
    recall_at_k: float
    mean_reciprocal_rank: float
    false_join_rate: float
    total_ms: float


def _canonical_pair(a: str, b: str) -> tuple[str, str]:
    return (a, b) if a <= b else (b, a)


def evaluate_benchmark(samples: list[BenchmarkSample], k: int = 3, config: MatchingConfig | None = None) -> BenchmarkReport:
    """Measure Precision@1, Precision@K, Recall@K, MRR, and false-join rate over labeled examples."""
    if not samples:
        raise ValueError("At least one labeled benchmark sample is required.")

    p1_hits = 0
    pk_hits = 0
    pk_total = 0
    recall_hits = 0
    recall_total = 0
    mrr_sum = 0.0
    total_ms = 0.0

    for sample in samples:
        res = run_pairwise_matching(sample.fragments, config=config)
        total_ms += res.processing_ms
        truth = {_canonical_pair(a, b) for a, b in sample.ground_truth_pairs}
        ranked = [_canonical_pair(c.fragment_a_id, c.fragment_b_id) for c in res.candidates]

        if ranked and ranked[0] in truth:
            p1_hits += 1

        top_k_preds = ranked[:k]
        if top_k_preds:
            hits_in_k = sum(1 for p in top_k_preds if p in truth)
            pk_hits += hits_in_k
            pk_total += len(top_k_preds)

        recall_hits += sum(1 for gt in truth if gt in ranked[: max(k, len(truth) * 2)])
        recall_total += len(truth)

        rr = 0.0
        for rank_idx, p in enumerate(ranked, start=1):
            if p in truth:
                rr = 1.0 / rank_idx
                break
        mrr_sum += rr

    n = len(samples)
    p_at_1 = round(p1_hits / n, 4)
    p_at_k = round(pk_hits / max(pk_total, 1), 4)
    r_at_k = round(recall_hits / max(recall_total, 1), 4)
    mrr = round(mrr_sum / n, 4)
    false_join = round(1.0 - p_at_k, 4)

    return BenchmarkReport(
        sample_count=n,
        top_k=k,
        precision_at_1=p_at_1,
        precision_at_k=p_at_k,
        recall_at_k=r_at_k,
        mean_reciprocal_rank=mrr,
        false_join_rate=false_join,
        total_ms=round(total_ms, 2),
    )
