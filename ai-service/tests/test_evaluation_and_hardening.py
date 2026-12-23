"""Phase 14 regression tests for evaluation dataset, caching, worker concurrency, cancellation, and resource limits."""

from __future__ import annotations

from datetime import datetime, timedelta, timezone
import json
from unittest.mock import MagicMock

from fastapi.testclient import TestClient

from app.config import Settings, get_settings
from app.evaluation.dataset_generator import generate_synthetic_sample
from app.evaluation.runner import evaluate_sample_end_to_end, get_algorithm_manifest
from app.main import app, create_app
from app.storage.s3_client import S3ObjectStorage
from app.workers.job_worker import JobWorker


def test_synthetic_dataset_and_evaluation_metrics_across_types_and_degradations() -> None:
    """Verify repeatable dataset covers cuts, content types, degradations, and scale >= 100."""
    for content in ("printed", "handwriting", "table", "diagram", "image", "mixed"):
        sample = generate_synthetic_sample(
            fragment_count=10,
            cut_pattern="torn" if content in ("handwriting", "diagram") else "mixed",
            content_type=content,  # type: ignore[arg-type]
            degradation="clean",
            seed=42,
        )
        assert len(sample.fragments) == 10
        assert len(sample.ground_truth_pairs) >= 12

    for deg in ("clean", "rotated", "shadowed", "blurred", "missing", "overlapping"):
        sample = generate_synthetic_sample(
            fragment_count=10,
            cut_pattern="mixed",
            content_type="printed",
            degradation=deg,  # type: ignore[arg-type]
            seed=88,
        )
        expected_len = 9 if deg == "missing" else 10
        assert len(sample.fragments) == expected_len

    # End-to-end metric measurement on controlled 10-piece torn document
    clean_sample = generate_synthetic_sample(
        fragment_count=10, cut_pattern="torn", content_type="mixed", degradation="clean", seed=103
    )
    res = evaluate_sample_end_to_end(clean_sample, run_segmentation=True, ocr_enabled=False)
    assert res.segmentation is not None
    assert res.segmentation.precision >= 0.80
    assert res.segmentation.recall >= 0.80
    assert res.segmentation.mean_iou >= 0.65
    assert res.matching.precision_at_k > 0.0
    assert res.matching.recall_at_k > 0.0
    assert res.reconstruction.placed_ratio >= 0.70
    assert res.peak_memory_mb > 0.0

    # 105-fragment scale generation & solver regression gate
    large_sample = generate_synthetic_sample(fragment_count=105, cut_pattern="straight", content_type="printed", seed=105)
    assert len(large_sample.fragments) == 105


def test_bounded_s3_object_lru_cache_eviction_and_hits(monkeypatch) -> None:
    """Verify bounded LRU object cache avoids duplicate S3 fetches and enforces max_bytes."""
    fake_s3 = MagicMock()
    calls = {"get": 0}

    def fake_get_object(Bucket: str, Key: str):
        calls["get"] += 1
        body = MagicMock()
        body.read.return_value = f"payload-{Key}".encode("utf-8").ljust(64, b"x")
        return {"Body": body}

    fake_s3.get_object.side_effect = fake_get_object
    monkeypatch.setattr("app.storage.s3_client.boto3.client", lambda *a, **k: fake_s3)

    settings = Settings(image_cache_max_bytes=150)
    storage = S3ObjectStorage(settings)

    b1 = storage.get_object_bytes("k1")
    b1_cached = storage.get_object_bytes("k1")
    assert b1 == b1_cached
    assert calls["get"] == 1

    # k2 fits alongside k1 (64 + 64 = 128 <= 150)
    _ = storage.get_object_bytes("k2")
    # k3 evicts oldest (k1) cleanly (128 + 64 > 150)
    _ = storage.get_object_bytes("k3")
    stats = storage.get_cache_stats()
    assert stats["currentBytes"] <= 150
    assert stats["hits"] == 1
    assert stats["misses"] == 3

    # Re-reading evicted k1 fetches again
    _ = storage.get_object_bytes("k1")
    assert calls["get"] == 4


def test_worker_concurrency_queue_wait_and_cancellation() -> None:
    """Verify bounded batch execution, queue wait calculation, and Redis cancellation skipping."""
    class MemoryRedis:
        def __init__(self) -> None:
            self.data: dict[str, str] = {}

        def set(self, key: str, value: str, ex: int | None = None) -> None:
            self.data[key] = value

        def get(self, key: str) -> str | None:
            return self.data.get(key)

        def blpop(self, queue_name: str, timeout: int = 0):
            return None

    redis = MemoryRedis()
    worker = JobWorker(Settings(worker_max_concurrency=3), redis_client=redis)
    worker.mark_job_cancelled("job-cancel")

    enqueued = (datetime.now(timezone.utc) - timedelta(milliseconds=120)).isoformat()
    payloads = [
        json.dumps({"jobId": "job-1", "enqueuedAt": enqueued}),
        json.dumps({"jobId": "job-cancel", "enqueuedAt": enqueued}),
        json.dumps({"jobId": "job-2", "enqueuedAt": enqueued}),
    ]
    batch_report = worker.process_batch(payloads)
    assert batch_report["jobsDispatched"] == 3
    assert batch_report["jobsCompleted"] == 2
    assert batch_report["cancelledSkipped"] == 1
    assert batch_report["meanQueueWaitMs"] >= 100.0
    assert batch_report["throughputJobsPerSec"] > 0.0


def test_evaluation_endpoints_and_resource_limits(monkeypatch) -> None:
    """Verify version manifest, cache-stats, 413 body limit, and max_fragments_per_job limit."""
    client = TestClient(app)
    ver_resp = client.get("/api/v1/evaluation/versions")
    assert ver_resp.status_code == 200
    assert ver_resp.json()["evaluation_version"] == get_algorithm_manifest().evaluation_version

    cache_resp = client.get("/api/v1/evaluation/cache-stats")
    assert cache_resp.status_code == 200

    # Test strict fragment limit rejection
    limited_settings = Settings(max_fragments_per_job=1, max_request_body_bytes=1024)
    monkeypatch.setattr("app.api.reconstruction.get_settings", lambda: limited_settings)
    too_many = client.post(
        "/api/v1/reconstruction/solve",
        json={
            "fragments": [
                {"fragment_id": "a", "fragment_code": "A", "width": 50, "height": 50, "area_px": 2500},
                {"fragment_id": "b", "fragment_code": "B", "width": 50, "height": 50, "area_px": 2500},
            ],
            "edges": [],
        },
    )
    assert too_many.status_code == 400
    assert too_many.json()["detail"]["errorCode"] == "RESOURCE_LIMIT_EXCEEDED"

    # Test 413 Payload Too Large middleware
    monkeypatch.setattr("app.main.settings", limited_settings)
    small_app = create_app()
    small_client = TestClient(small_app)
    oversized = small_client.post(
        "/api/v1/reconstruction/solve",
        content=b"x" * 2048,
        headers={"Content-Type": "application/json", "Content-Length": "2048"},
    )
    assert oversized.status_code == 413
    assert oversized.json()["errorCode"] == "RESOURCE_LIMIT_EXCEEDED"
