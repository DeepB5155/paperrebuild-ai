"""Smoke tests for the PaperRebuild AI worker skeleton."""

import json

from app.config import Settings
from app.workers.job_worker import HEARTBEAT_KEY, JobWorker


class FakeRedis:
    def __init__(self, queued_items=None):
        self.queued_items = list(queued_items or [])
        self.stored = {}

    def set(self, key, value, ex=None):
        self.stored[key] = (value, ex)

    def blpop(self, queue_name, timeout=0):
        if not self.queued_items:
            return None
        return (queue_name, self.queued_items.pop(0))


def test_worker_run_once_publishes_heartbeat_and_handles_message() -> None:
    fake_redis = FakeRedis(
        queued_items=[json.dumps({"jobId": "job-001", "correlationId": "corr-abc"})]
    )
    worker = JobWorker(settings=Settings(), redis_client=fake_redis)

    processed = worker.run_once()
    assert processed is True
    assert HEARTBEAT_KEY in fake_redis.stored


def test_worker_run_once_returns_false_when_queue_empty() -> None:
    fake_redis = FakeRedis()
    worker = JobWorker(settings=Settings(), redis_client=fake_redis)

    processed = worker.run_once()
    assert processed is False
    assert HEARTBEAT_KEY in fake_redis.stored
