"""Background worker for PaperRebuild AI with bounded concurrency, queue-wait tracking, and cancellation."""

from concurrent.futures import ThreadPoolExecutor, as_completed
from datetime import datetime, timezone
import json
import logging
import signal
import sys
import time
import uuid

from redis import Redis
from redis.exceptions import RedisError

from app.api.processing import AnalyzeUploadRequest, run_analyze_for_storage
from app.config import Settings, get_settings
from app.large_scale.checkpointing import (
    PARTITION_QUEUE_NAMES,
    InMemoryCheckpointStore,
    run_or_resume_sharded_matching_job,
    select_queue_partition,
)
from app.logging_config import configure_logging, correlation_id_var
from app.matching.models import FragmentMatchInput, MatchingConfig
from app.storage import ObjectStorageProtocol, get_object_storage

logger = logging.getLogger(__name__)
HEARTBEAT_KEY = "paperrebuild:worker:heartbeat"
CANCELLED_KEY_PREFIX = "paperrebuild:job:cancelled:"


def _compute_queue_wait_ms(envelope: dict) -> float:
    raw_ts = envelope.get("enqueuedAt")
    if not raw_ts or not isinstance(raw_ts, str):
        return 0.0
    try:
        dt = datetime.fromisoformat(raw_ts.replace("Z", "+00:00"))
        delta_ms = (datetime.now(timezone.utc) - dt).total_seconds() * 1000.0
        return round(max(0.0, delta_ms), 2)
    except Exception:
        return 0.0


class JobWorker:
    """Idempotent Redis queue consumer supporting batch concurrency and cancellation."""

    def __init__(
        self,
        settings: Settings,
        redis_client: Redis | None = None,
        storage: ObjectStorageProtocol | None = None,
    ) -> None:
        self._settings = settings
        self._redis = redis_client or Redis.from_url(settings.redis_url, decode_responses=True)
        self._storage = storage
        self._running = True

    def stop(self) -> None:
        """Signal the worker loop to exit cleanly after the current poll."""
        logger.info("Shutdown signal received; stopping worker loop.")
        self._running = False

    def mark_job_cancelled(self, job_id: str, ttl_seconds: int = 3600) -> None:
        """Record a cancellation marker in Redis so pending/in-flight jobs skip safely."""
        try:
            self._redis.set(f"{CANCELLED_KEY_PREFIX}{job_id}", "1", ex=ttl_seconds)
        except Exception as exc:
            logger.warning("Failed setting cancellation flag for jobId=%s: %s", job_id, exc)

    def is_job_cancelled(self, job_id: str) -> bool:
        """Check whether jobId has been marked cancelled in Redis."""
        get_fn = getattr(self._redis, "get", None)
        if not callable(get_fn):
            stored = getattr(self._redis, "stored", None)
            if isinstance(stored, dict):
                return f"{CANCELLED_KEY_PREFIX}{job_id}" in stored
            return False
        try:
            return bool(get_fn(f"{CANCELLED_KEY_PREFIX}{job_id}"))
        except Exception:
            return False

    def publish_heartbeat(self, status: str = "idle") -> None:
        """Record worker liveness, concurrency limit, and partitioned queues in Redis."""
        payload = {
            "service": "paperrebuild-ai-worker",
            "status": status,
            "maxConcurrency": max(1, int(self._settings.worker_max_concurrency)),
            "partitionQueues": [
                *self._settings.worker_partition_queues,
                self._settings.worker_queue_name,
            ],
            "timestamp": datetime.now(timezone.utc).isoformat(),
        }
        self._redis.set(HEARTBEAT_KEY, json.dumps(payload), ex=30)

    def enqueue_partitioned(self, raw_payload: str, fragment_count: int = 1, job_type: str = "") -> str:
        """Push job JSON onto the priority partition matching fragment scale."""
        partition = select_queue_partition(fragment_count, job_type)
        qname = PARTITION_QUEUE_NAMES.get(partition, self._settings.worker_queue_name)
        rpush_fn = getattr(self._redis, "rpush", None)
        if callable(rpush_fn):
            rpush_fn(qname, raw_payload)
        return qname

    def handle_raw_message(self, raw_payload: str) -> dict[str, object]:
        """Parse and dispatch a queued job envelope, respecting cancellation and recording queue wait."""
        started = time.perf_counter()
        envelope = json.loads(raw_payload)
        job_id = str(envelope.get("jobId", "unknown"))
        job_type = str(envelope.get("jobType", ""))
        correlation_id = str(envelope.get("correlationId") or uuid.uuid4())
        queue_wait_ms = _compute_queue_wait_ms(envelope)

        token = correlation_id_var.set(correlation_id)
        try:
            if self.is_job_cancelled(job_id):
                logger.info("Skipping cancelled jobId=%s waitMs=%.2f", job_id, queue_wait_ms)
                return {
                    "jobId": job_id,
                    "correlationId": correlation_id,
                    "status": "cancelled",
                    "queueWaitMs": queue_wait_ms,
                    "processingMs": 0.0,
                }

            if job_type == "upload_preprocessing":
                storage = self._storage or get_object_storage()
                req = AnalyzeUploadRequest.model_validate(envelope["payload"])
                result = run_analyze_for_storage(req, storage)
                proc_ms = round((time.perf_counter() - started) * 1000.0, 2)
                logger.info(
                    "Completed queued upload preprocessing jobId=%s uploadId=%s waitMs=%.1f procMs=%.1f score=%.1f",
                    job_id,
                    result.upload_id,
                    queue_wait_ms,
                    proc_ms,
                    result.report.metrics.quality_score,
                )
                return {
                    "jobId": job_id,
                    "correlationId": correlation_id,
                    "status": "completed",
                    "uploadId": result.upload_id,
                    "queueWaitMs": queue_wait_ms,
                    "processingMs": proc_ms,
                }

            if job_type == "large_scale_matching":
                payload = envelope.get("payload") or {}
                frags = [FragmentMatchInput.model_validate(f) for f in payload.get("fragments", [])]
                m_cfg = MatchingConfig.model_validate(payload.get("matchingConfig") or {})
                shard_sz = int(payload.get("shardSize") or 40)
                stop_after = payload.get("stopAfterShard")
                cp_store = (
                    self._redis
                    if callable(getattr(self._redis, "get", None))
                    else InMemoryCheckpointStore()
                )
                rep = run_or_resume_sharded_matching_job(
                    job_id=job_id,
                    fragments=frags,
                    config=m_cfg,
                    checkpoint_store=cp_store,
                    shard_size=shard_sz,
                    is_cancelled_fn=self.is_job_cancelled,
                    stop_after_shard=int(stop_after) if stop_after is not None else None,
                )
                return {
                    "jobId": job_id,
                    "correlationId": correlation_id,
                    "status": rep.status,
                    "resumedFromCheckpoint": rep.resumed_from_checkpoint,
                    "resumedFromShard": rep.resumed_from_shard,
                    "completedShards": rep.completed_shards,
                    "totalShards": rep.total_shards,
                    "candidatesProduced": rep.candidates_produced,
                    "queuePartition": rep.queue_partition,
                    "queueWaitMs": queue_wait_ms,
                    "processingMs": rep.elapsed_ms,
                    "determinismSha256": rep.determinism_sha256,
                }

            proc_ms = round((time.perf_counter() - started) * 1000.0, 2)
            logger.info("Received placeholder job message jobId=%s waitMs=%.1f", job_id, queue_wait_ms)
            return {
                "jobId": job_id,
                "correlationId": correlation_id,
                "status": "acknowledged_skeleton",
                "queueWaitMs": queue_wait_ms,
                "processingMs": proc_ms,
            }
        finally:
            correlation_id_var.reset(token)

    def process_batch(
        self,
        raw_payloads: list[str],
        max_workers: int | None = None,
    ) -> dict[str, object]:
        """Execute a batch of queued messages concurrently under configured worker limit."""
        t0 = time.perf_counter()
        if not raw_payloads:
            return {
                "jobsDispatched": 0,
                "jobsCompleted": 0,
                "cancelledSkipped": 0,
                "meanQueueWaitMs": 0.0,
                "totalWallMs": 0.0,
                "throughputJobsPerSec": 0.0,
                "results": [],
            }

        concurrency = max(1, min(int(max_workers or self._settings.worker_max_concurrency), len(raw_payloads)))
        results: list[dict[str, object]] = []
        with ThreadPoolExecutor(max_workers=concurrency) as pool:
            futures = [pool.submit(self.handle_raw_message, raw) for raw in raw_payloads]
            for fut in as_completed(futures, timeout=self._settings.job_timeout_seconds):
                results.append(fut.result())

        wall_ms = round((time.perf_counter() - t0) * 1000.0, 2)
        cancelled = sum(1 for r in results if r.get("status") == "cancelled")
        completed = len(results) - cancelled
        waits = [float(r.get("queueWaitMs", 0.0)) for r in results]
        mean_wait = round(sum(waits) / len(waits), 2) if waits else 0.0
        throughput = round(len(results) / max(wall_ms / 1000.0, 1e-6), 2)

        return {
            "jobsDispatched": len(raw_payloads),
            "jobsCompleted": completed,
            "cancelledSkipped": cancelled,
            "meanQueueWaitMs": mean_wait,
            "totalWallMs": wall_ms,
            "throughputJobsPerSec": throughput,
            "results": results,
        }

    def run_once(self) -> bool:
        """Publish heartbeat and drain priority-partitioned queues under bounded concurrency."""
        self.publish_heartbeat()
        queue_keys = [
            *self._settings.worker_partition_queues,
            self._settings.worker_queue_name,
        ]
        # Preserve backwards-compatible single-key signature if blpop only takes 1 string key in a stub
        try:
            item = self._redis.blpop(
                queue_keys,
                timeout=self._settings.worker_poll_interval_seconds,
            )
        except TypeError:
            item = self._redis.blpop(
                self._settings.worker_queue_name,
                timeout=self._settings.worker_poll_interval_seconds,
            )
        if item is None:
            return False

        popped_queue, first_payload = item
        batch = [first_payload]

        # Opportunistically drain interactive -> default -> legacy -> large_scale up to concurrency cap
        lpop_fn = getattr(self._redis, "lpop", None)
        max_batch = max(1, int(self._settings.worker_max_concurrency))
        if callable(lpop_fn) and max_batch > 1:
            drain_order = list(dict.fromkeys([*self._settings.worker_partition_queues, self._settings.worker_queue_name, popped_queue]))
            for qk in drain_order:
                while len(batch) < max_batch:
                    extra = lpop_fn(qk)
                    if extra is None:
                        break
                    batch.append(extra)
                if len(batch) >= max_batch:
                    break

        if len(batch) == 1:
            self.handle_raw_message(batch[0])
        else:
            self.process_batch(batch, max_workers=max_batch)
        return True

    def run_forever(self) -> None:
        """Continuously poll Redis until stopped."""
        logger.info(
            "Starting AI worker listening on queue=%s concurrency=%d",
            self._settings.worker_queue_name,
            self._settings.worker_max_concurrency,
        )
        while self._running:
            try:
                self.run_once()
            except RedisError as exc:
                logger.warning("Redis connection error in worker loop: %s", exc.__class__.__name__)
                time.sleep(self._settings.worker_poll_interval_seconds)
            except Exception:
                logger.exception("Unexpected error in worker loop")
                time.sleep(self._settings.worker_poll_interval_seconds)

        logger.info("AI worker stopped cleanly.")


def main() -> int:
    """Worker CLI entrypoint."""
    settings = get_settings()
    configure_logging(settings.ai_log_level)
    worker = JobWorker(settings=settings)

    def _handle_signal(_signum: int, _frame: object) -> None:
        worker.stop()

    signal.signal(signal.SIGTERM, _handle_signal)
    signal.signal(signal.SIGINT, _handle_signal)

    worker.run_forever()
    return 0


if __name__ == "__main__":
    sys.exit(main())
