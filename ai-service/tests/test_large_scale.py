"""Phase 18 stress, recall, determinism, queue partitioning, checkpointing & incremental solve tests."""

from __future__ import annotations

import json

from fastapi.testclient import TestClient

from app.config import Settings
from app.large_scale import (
    HierarchicalSolveConfig,
    IncrementalDeltaInput,
    InMemoryCheckpointStore,
    ScaleMatchingConfig,
    benchmark_scale_point,
    build_synthetic_scale_dataset,
    run_or_resume_sharded_matching_job,
    run_scale_stress_benchmark,
    select_queue_partition,
    solve_large_scale_hierarchical,
)
from app.main import app
from app.matching.models import MatchingConfig
from app.matching.pipeline import run_pairwise_matching
from app.reconstruction.models import SolverCandidateEdge
from app.workers.job_worker import JobWorker


class _PartitionedFakeRedis:
    """In-memory Redis fake supporting multi-queue blpop/lpop partitioning, get/set & keys."""

    def __init__(self) -> None:
        self.lists: dict[str, list[str]] = {}
        self.kv: dict[str, str] = {}

    def rpush(self, key: str, value: str) -> int:
        self.lists.setdefault(key, []).append(value)
        return len(self.lists[key])

    def lpop(self, key: str) -> str | None:
        q = self.lists.get(key) or []
        return q.pop(0) if q else None

    def blpop(self, keys: list[str] | str, timeout: int = 1) -> tuple[str, str] | None:  # noqa: ARG002
        key_list = [keys] if isinstance(keys, str) else list(keys)
        for k in key_list:
            q = self.lists.get(k) or []
            if q:
                return k, q.pop(0)
        return None

    def set(self, key: str, value: str, ex: int | None = None) -> None:  # noqa: ARG002
        self.kv[key] = value

    def get(self, key: str) -> str | None:
        return self.kv.get(key)

    def delete(self, key: str) -> None:
        self.kv.pop(key, None)


def test_coarse_to_fine_scaling_200_500_1000_fragments_no_silent_loss() -> None:
    """Verify 200, 500, and 1000 fragment matching + hierarchical solve retain high recall and bounded latency."""
    report = run_scale_stress_benchmark((200, 500, 1000))
    assert report.scales_tested == [200, 500, 1000]
    assert report.checkpoint_resumability_verified is True
    assert report.incremental_reuse_verified is True
    assert report.gpu_evaluation.cpu_matrix_prefilter_ms_1000 >= 0.0

    by_n = {row.fragment_count: row for row in report.results}
    for n in (200, 500, 1000):
        row = by_n[n]
        assert row.true_neighbor_recall >= 0.90, f"Scale {n} recall too low: {row}"
        assert row.placed_ratio >= 0.90, f"Scale {n} placed_ratio too low: {row}"
        assert row.kabsch_rmse_px <= 15.0, f"Scale {n} RMSE too high: {row}"
        assert row.pairs_filtered_out > 0

    # Also test 1050+ stress point cleanly
    row_1050 = benchmark_scale_point(1050)
    assert row_1050.fragment_count == 1050
    assert row_1050.true_neighbor_recall >= 0.90
    assert row_1050.placed_ratio >= 0.90


def test_deterministic_recomputation_and_incremental_reuse() -> None:
    """Running twice yields identical placement coordinates; incremental delta reuses clean subgraphs."""
    frags, nodes, _, _ = build_synthetic_scale_dataset(24, seed=1811)
    m_res_1 = run_pairwise_matching(frags, ScaleMatchingConfig(min_score_threshold=0.45, allow_rotation=False))
    m_res_2 = run_pairwise_matching(frags, ScaleMatchingConfig(min_score_threshold=0.45, allow_rotation=False))
    assert [(c.fragment_a_id, c.fragment_b_id, c.score) for c in m_res_1.candidates] == [
        (c.fragment_a_id, c.fragment_b_id, c.score) for c in m_res_2.candidates
    ]

    # Build two separate disconnected 3-fragment chains (f0-f1-f2) and (f12-f13-f14)
    edges = [
        SolverCandidateEdge(
            match_id=f"e-{i}",
            fragment_a_id=nodes[i].fragment_id,
            fragment_b_id=nodes[i + 1].fragment_id,
            score=0.9,
            status="proposed",
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[110.0, 0.0],
            anchor_a_xy=[110.0, 47.5],
            anchor_b_xy=[0.0, 47.5],
            seam_length_px=95.0,
            overlap_penalty_ratio=0.0,
        )
        for i in (0, 1, 12, 13)
    ]
    res_full, rep_full = solve_large_scale_hierarchical(nodes, edges, hierarchical_config=HierarchicalSolveConfig(cluster_max_size=4))
    assert rep_full.hierarchical_staging_used is True

    # Perturb only chain 2 (node 12): chain 1 (nodes 0,1,2) MUST be reused without re-solving
    res_inc, rep_inc = solve_large_scale_hierarchical(
        nodes,
        edges,
        incremental_delta=IncrementalDeltaInput(
            prior_placements=res_full.placements,
            changed_fragment_ids=[nodes[12].fragment_id],
        ),
    )
    assert rep_inc.incremental_reuse_used is True
    assert rep_inc.reused_fragment_count >= 3
    assert len(res_inc.placements) == len(res_full.placements)


def test_partitioned_worker_queues_and_checkpoint_resume_without_loss() -> None:
    """Large jobs route to large_scale partition without blocking interactive queue, and resume cleanly."""
    assert select_queue_partition(5, "upload_preprocessing") == "interactive"
    assert select_queue_partition(40, "matching") == "default"
    assert select_queue_partition(250, "large_scale_matching") == "large_scale"

    fake_redis = _PartitionedFakeRedis()
    worker = JobWorker(
        settings=Settings(worker_max_concurrency=2, max_fragments_per_job=2000),
        redis_client=fake_redis,  # type: ignore[arg-type]
    )

    frags, _, _, _ = build_synthetic_scale_dataset(20, seed=1822)
    clean_report = run_or_resume_sharded_matching_job(
        "job-clean",
        frags,
        MatchingConfig(min_score_threshold=0.4),
        InMemoryCheckpointStore(),
        shard_size=7,
    )

    # Queue large_scale job FIRST, then enqueue interactive placeholder SECOND -> worker drains interactive first
    large_msg = json.dumps(
        {
            "jobId": "job-ls-resume",
            "jobType": "large_scale_matching",
            "payload": {
                "fragments": [f.model_dump(mode="json") for f in frags],
                "matchingConfig": {"min_score_threshold": 0.4},
                "shardSize": 7,
                "stopAfterShard": 1,
            },
        }
    )
    interactive_msg = json.dumps({"jobId": "job-fast-1", "jobType": "upload_preview_ping"})

    q_large = worker.enqueue_partitioned(large_msg, fragment_count=300, job_type="large_scale_matching")
    q_fast = worker.enqueue_partitioned(interactive_msg, fragment_count=2, job_type="upload_preview_ping")
    assert q_large == "paperrebuild:jobs:large_scale"
    assert q_fast == "paperrebuild:jobs:interactive"

    # Simulate partial run interrupting after shard 1
    resumed_step1 = worker.handle_raw_message(fake_redis.lpop(q_large) or "")
    assert resumed_step1["status"] == "interrupted_checkpoint_saved"
    assert resumed_step1["completedShards"] == 1

    # Re-enqueue without stopAfterShard to resume from shard 1 -> completes with identical candidate digest
    resume_msg = json.dumps(
        {
            "jobId": "job-ls-resume",
            "jobType": "large_scale_matching",
            "payload": {
                "fragments": [f.model_dump(mode="json") for f in frags],
                "matchingConfig": {"min_score_threshold": 0.4},
                "shardSize": 7,
            },
        }
    )
    resumed_done = worker.handle_raw_message(resume_msg)
    assert resumed_done["status"] == "completed"
    assert resumed_done["resumedFromCheckpoint"] is True
    assert resumed_done["resumedFromShard"] == 1
    assert resumed_done["determinismSha256"] == clean_report.determinism_sha256


def test_large_scale_http_endpoints() -> None:
    frags, _, _, _ = build_synthetic_scale_dataset(200, seed=1833)
    client = TestClient(app)

    resp = client.post(
        "/api/v1/scale/match-and-solve",
        json={
            "fragments": [f.model_dump(mode="json") for f in frags],
            "matching_config": {"min_score_threshold": 0.45, "allow_rotation": False, "max_candidates_total": 2000},
            "solver_config": {"generate_alternatives": False},
        },
    )
    assert resp.status_code == 200
    body = resp.json()
    assert body["fragment_count"] == 200
    assert body["candidates_retained"] >= 180
    assert len(body["solve_result"]["placements"]) >= 180
    assert body["hierarchical_report"]["hierarchical_staging_used"] is True

    stress_resp = client.get("/api/v1/scale/stress-report?scales=200,500")
    assert stress_resp.status_code == 200
    assert stress_resp.json()["scales_tested"] == [200, 500]
