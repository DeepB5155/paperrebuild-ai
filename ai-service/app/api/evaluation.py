"""Internal evaluation, algorithm version manifest, cache diagnostics, and cancellation endpoints."""

from __future__ import annotations

from fastapi import APIRouter
from redis import Redis

from app.config import get_settings
from app.evaluation.models import AlgorithmVersionManifest
from app.evaluation.runner import get_algorithm_manifest
from app.storage import get_object_storage
from app.workers.job_worker import CANCELLED_KEY_PREFIX

router = APIRouter(prefix="/api/v1/evaluation", tags=["Evaluation & Ops"])


@router.get("/versions", response_model=AlgorithmVersionManifest)
def get_versions() -> AlgorithmVersionManifest:
    """Return tracked algorithm and benchmark versions."""
    return get_algorithm_manifest()


@router.get("/cache-stats")
def get_cache_stats() -> dict[str, int]:
    """Return bounded S3/MinIO object cache usage stats."""
    storage = get_object_storage()
    fn = getattr(storage, "get_cache_stats", None)
    if callable(fn):
        return fn()
    return {"hits": 0, "misses": 0, "entries": 0, "currentBytes": 0, "maxBytes": 0}


@router.post("/jobs/{job_id}/cancel")
def cancel_worker_job(job_id: str) -> dict[str, str]:
    """Publish cancellation marker in Redis so queued/pending worker jobs skip cleanly."""
    settings = get_settings()
    try:
        r = Redis.from_url(settings.redis_url, decode_responses=True, socket_connect_timeout=1.5)
        r.set(f"{CANCELLED_KEY_PREFIX}{job_id}", "1", ex=3600)
        return {"jobId": job_id, "status": "cancelled_marker_set"}
    except Exception:
        return {"jobId": job_id, "status": "cancelled_local_only"}
