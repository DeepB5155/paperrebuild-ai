"""Resumable checkpointed execution and queue-partition routing for large reconstruction jobs."""

from __future__ import annotations

from datetime import datetime, timezone
import hashlib
import json
import time
from typing import Any, Protocol

from app.large_scale.models import (
    CheckpointShardState,
    QueuePartition,
    ResumableJobRunReport,
)
from app.matching.candidate_filter import compute_edge_pair_rotation
from app.matching.edge_matching import (
    compute_fast_edge_shape_score,
    evaluate_edge_pair_geometry_and_shape,
    prepare_fragment_cache,
)
from app.matching.models import FragmentMatchInput, MatchingConfig
from app.matching.pixel_matching import evaluate_visual_and_color_continuity
from app.matching.scoring import compute_normalized_score

PARTITION_QUEUE_NAMES: dict[QueuePartition, str] = {
    "interactive": "paperrebuild:jobs:interactive",
    "default": "paperrebuild:jobs:default",
    "large_scale": "paperrebuild:jobs:large_scale",
}

CHECKPOINT_KEY_PREFIX = "paperrebuild:checkpoint:"


class CheckpointStoreProtocol(Protocol):
    """Abstract key-value store (Redis or in-memory test double) for durable checkpoints."""

    def get(self, key: str) -> str | None: ...
    def set(self, key: str, value: str, ex: int | None = None) -> Any: ...
    def delete(self, key: str) -> Any: ...


class InMemoryCheckpointStore:
    """Thread-safe in-memory checkpoint store for unit/API verification without Redis."""

    def __init__(self) -> None:
        self._data: dict[str, str] = {}

    def get(self, key: str) -> str | None:
        return self._data.get(key)

    def set(self, key: str, value: str, ex: int | None = None) -> None:  # noqa: ARG002
        self._data[key] = value

    def delete(self, key: str) -> None:
        self._data.pop(key, None)


def select_queue_partition(fragment_count: int, job_type: str = "") -> QueuePartition:
    """Route small interactive work ahead of 200-1000+ fragment batch reconstruction jobs."""
    if fragment_count >= 100 or "large_scale" in job_type:
        return "large_scale"
    if fragment_count <= 12 and ("upload" in job_type or "preview" in job_type or "render" in job_type):
        return "interactive"
    return "default"


def _candidate_digest(candidates: list[dict[str, Any]]) -> str:
    stable = sorted(
        candidates,
        key=lambda c: (
            str(c.get("fragment_a_id", "")),
            str(c.get("fragment_b_id", "")),
            -float(c.get("score", 0.0)),
        ),
    )
    raw = json.dumps(stable, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(raw).hexdigest()


def run_or_resume_sharded_matching_job(
    job_id: str,
    fragments: list[FragmentMatchInput],
    config: MatchingConfig,
    checkpoint_store: CheckpointStoreProtocol,
    *,
    shard_size: int = 40,
    is_cancelled_fn: Any | None = None,
    stop_after_shard: int | None = None,
) -> ResumableJobRunReport:
    """Execute fragment pairwise matching in deterministic shards with durable resume checkpoints.

    If interrupted after `stop_after_shard` or cancelled, saves completed shard results so
    a subsequent invocation with the same `job_id` resumes cleanly from `completed_shards`
    without re-computing completed shards or silently losing candidates.
    """
    t0 = time.perf_counter()
    partition = select_queue_partition(len(fragments), "large_scale_matching")
    cp_key = f"{CHECKPOINT_KEY_PREFIX}{job_id}"

    # Deterministic fragment ordering guarantees shard boundaries and resumable output match cleanly
    ordered = sorted(fragments, key=lambda f: f.fragment_id)
    n = len(ordered)
    shards: list[tuple[int, int]] = [(s, min(n, s + max(1, shard_size))) for s in range(0, n, max(1, shard_size))]
    total_shards = max(1, len(shards))

    # Load prior checkpoint if present
    resumed = False
    resumed_from_shard = 0
    accumulated: list[dict[str, Any]] = []
    prior_resumed_count = 0

    existing_raw = checkpoint_store.get(cp_key)
    if existing_raw:
        prior = CheckpointShardState.model_validate_json(existing_raw)
        if prior.completed_shards > 0 and prior.completed_shards <= total_shards:
            resumed = True
            resumed_from_shard = prior.completed_shards
            accumulated = list(prior.accumulated_candidates)
            prior_resumed_count = prior.resumed_count + 1

    caches = [prepare_fragment_cache(f) for f in ordered]
    filtered_out = 0
    completed_shards = resumed_from_shard

    for shard_idx in range(resumed_from_shard, len(shards)):
        if callable(is_cancelled_fn) and is_cancelled_fn(job_id):
            checkpoint_store.set(
                cp_key,
                CheckpointShardState(
                    job_id=job_id,
                    stage="interrupted",
                    total_shards=total_shards,
                    completed_shards=completed_shards,
                    resumed_count=prior_resumed_count,
                    queue_partition=partition,
                    accumulated_candidates=accumulated,
                    updated_at_iso=datetime.now(timezone.utc).isoformat(),
                ).model_dump_json(),
                ex=3600,
            )
            return ResumableJobRunReport(
                job_id=job_id,
                status="cancelled",
                resumed_from_checkpoint=resumed,
                resumed_from_shard=resumed_from_shard,
                total_shards=total_shards,
                completed_shards=completed_shards,
                candidates_produced=len(accumulated),
                pairs_filtered_out=filtered_out,
                queue_partition=partition,
                elapsed_ms=round((time.perf_counter() - t0) * 1000.0, 2),
                determinism_sha256=_candidate_digest(accumulated),
            )

        s_start, s_end = shards[shard_idx]
        for ia in range(s_start, s_end):
            fa = ordered[ia]
            ca = caches[ia]
            for ib in range(ia + 1, n):
                fb = ordered[ib]
                cb = caches[ib]
                best_pair: dict[str, Any] | None = None
                best_score = config.min_score_threshold - 1e-6

                for seg_a in fa.edges.segments:
                    if seg_a.length_px < config.min_edge_length_px:
                        continue
                    for seg_b in fb.edges.segments:
                        if seg_b.length_px < config.min_edge_length_px:
                            continue
                        len_ratio = min(seg_a.length_px, seg_b.length_px) / max(seg_a.length_px, seg_b.length_px, 1e-6)
                        if len_ratio < config.min_edge_length_ratio:
                            filtered_out += 1
                            continue
                        rot = compute_edge_pair_rotation(seg_a, seg_b)
                        if not config.allow_rotation and abs(rot) > 18.0:
                            filtered_out += 1
                            continue
                        lr, edge_s, edge_notes = compute_fast_edge_shape_score(seg_a, seg_b, cache_a=ca, cache_b=cb)
                        geo_s, edge_s, tf, geo_notes = evaluate_edge_pair_geometry_and_shape(
                            fa, fb, seg_a, seg_b, rot, cache_a=ca, cache_b=cb, precomputed_edge=(lr, edge_s, edge_notes)
                        )
                        if tf.overlap_penalty_ratio > config.max_polygon_overlap_ratio:
                            filtered_out += 1
                            continue
                        aa = (tf.anchor_a_xy[0], tf.anchor_a_xy[1])
                        ab = (tf.anchor_b_xy[0], tf.anchor_b_xy[1])
                        vis_s, col_s, vis_notes = evaluate_visual_and_color_continuity(
                            fa, fb, seg_a, seg_b, tf.relative_rotation_deg, ab, aa, cache_a=ca, cache_b=cb
                        )
                        bd = compute_normalized_score(
                            config.weights, geo_s, edge_s, vis_s, None, col_s, geo_notes + vis_notes
                        )
                        if bd.normalized_total >= config.min_score_threshold and bd.normalized_total > best_score:
                            best_score = bd.normalized_total
                            best_pair = {
                                "fragment_a_id": fa.fragment_id,
                                "fragment_b_id": fb.fragment_id,
                                "score": bd.normalized_total,
                                "relative_rotation_deg": tf.relative_rotation_deg,
                            }
                if best_pair is not None:
                    accumulated.append(best_pair)

        completed_shards = shard_idx + 1
        checkpoint_store.set(
            cp_key,
            CheckpointShardState(
                job_id=job_id,
                stage="matching_shards" if completed_shards < total_shards else "completed",
                total_shards=total_shards,
                completed_shards=completed_shards,
                resumed_count=prior_resumed_count,
                queue_partition=partition,
                accumulated_candidates=accumulated,
                updated_at_iso=datetime.now(timezone.utc).isoformat(),
            ).model_dump_json(),
            ex=3600,
        )

        if stop_after_shard is not None and completed_shards >= stop_after_shard and completed_shards < total_shards:
            return ResumableJobRunReport(
                job_id=job_id,
                status="interrupted_checkpoint_saved",
                resumed_from_checkpoint=resumed,
                resumed_from_shard=resumed_from_shard,
                total_shards=total_shards,
                completed_shards=completed_shards,
                candidates_produced=len(accumulated),
                pairs_filtered_out=filtered_out,
                queue_partition=partition,
                elapsed_ms=round((time.perf_counter() - t0) * 1000.0, 2),
                determinism_sha256=_candidate_digest(accumulated),
            )

    return ResumableJobRunReport(
        job_id=job_id,
        status="completed",
        resumed_from_checkpoint=resumed,
        resumed_from_shard=resumed_from_shard,
        total_shards=total_shards,
        completed_shards=completed_shards,
        candidates_produced=len(accumulated),
        pairs_filtered_out=filtered_out,
        queue_partition=partition,
        elapsed_ms=round((time.perf_counter() - t0) * 1000.0, 2),
        determinism_sha256=_candidate_digest(accumulated),
    )
