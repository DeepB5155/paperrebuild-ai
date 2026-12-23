"""Liveness and readiness health endpoints for the AI service."""

import logging
import time
from typing import Any

from fastapi import APIRouter, Depends, Response, status
import httpx
from redis.asyncio import Redis

from app.config import Settings, get_settings
from app.logging_config import correlation_id_var

logger = logging.getLogger(__name__)
router = APIRouter(tags=["health"])


async def check_redis(settings: Settings) -> dict[str, Any]:
    """Verify Redis connectivity with PING."""
    started = time.perf_counter()
    client: Redis | None = None
    try:
        client = Redis.from_url(
            settings.redis_url,
            socket_connect_timeout=settings.health_check_timeout_seconds,
            socket_timeout=settings.health_check_timeout_seconds,
        )
        pong = await client.ping()
        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        return {
            "status": "healthy" if pong else "unhealthy",
            "durationMs": elapsed_ms,
        }
    except Exception as exc:
        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        logger.warning("Redis readiness check failed: %s", exc.__class__.__name__)
        return {
            "status": "unhealthy",
            "durationMs": elapsed_ms,
            "error": exc.__class__.__name__,
        }
    finally:
        if client is not None:
            await client.aclose()


async def check_storage(settings: Settings) -> dict[str, Any]:
    """Verify MinIO/S3 endpoint liveness without exposing credentials."""
    started = time.perf_counter()
    endpoint = settings.storage_endpoint.rstrip("/")
    health_url = f"{endpoint}/minio/health/live"
    try:
        async with httpx.AsyncClient(timeout=settings.health_check_timeout_seconds) as client:
            resp = await client.get(health_url)
        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        is_healthy = resp.status_code == 200
        return {
            "status": "healthy" if is_healthy else "unhealthy",
            "durationMs": elapsed_ms,
            "configured": bool(settings.storage_access_key and settings.storage_secret_key),
        }
    except Exception as exc:
        elapsed_ms = round((time.perf_counter() - started) * 1000, 2)
        logger.warning("Object storage readiness check failed: %s", exc.__class__.__name__)
        return {
            "status": "unhealthy",
            "durationMs": elapsed_ms,
            "error": exc.__class__.__name__,
        }


@router.get("/health/live")
async def liveness(settings: Settings = Depends(get_settings)) -> dict[str, Any]:
    """Fast liveness probe indicating the FastAPI process is responsive."""
    return {
        "status": "healthy",
        "service": settings.service_name,
        "version": settings.service_version,
        "correlationId": correlation_id_var.get(),
    }


@router.get("/health/ready")
async def readiness(
    response: Response,
    settings: Settings = Depends(get_settings),
) -> dict[str, Any]:
    """Readiness probe checking downstream Redis and object storage dependencies."""
    redis_check = await check_redis(settings)
    storage_check = await check_storage(settings)

    dependencies = {
        "redis": redis_check,
        "storage": storage_check,
    }
    all_healthy = all(dep["status"] == "healthy" for dep in dependencies.values())

    if not all_healthy:
        response.status_code = status.HTTP_503_SERVICE_UNAVAILABLE

    return {
        "status": "healthy" if all_healthy else "unhealthy",
        "service": settings.service_name,
        "version": settings.service_version,
        "correlationId": correlation_id_var.get(),
        "dependencies": dependencies,
    }


@router.get("/health")
async def health(
    response: Response,
    settings: Settings = Depends(get_settings),
) -> dict[str, Any]:
    """Combined health endpoint delegating to readiness checks."""
    return await readiness(response=response, settings=settings)


@router.get("/metrics", include_in_schema=False)
def metrics() -> Response:
    """Expose Prometheus-format metrics for HTTP traffic and bounded object cache."""
    from app.main import get_ai_http_metrics
    from app.storage import get_object_storage

    m = get_ai_http_metrics()
    storage = get_object_storage()
    cache = storage.get_cache_stats() if hasattr(storage, "get_cache_stats") else {
        "hits": 0, "misses": 0, "entries": 0, "currentBytes": 0, "maxBytes": 0
    }
    lines = [
        "# HELP paperrebuild_ai_requests_total Total HTTP requests handled by AI service.",
        "# TYPE paperrebuild_ai_requests_total counter",
        f"paperrebuild_ai_requests_total {int(m['requests_total'])}",
        "# HELP paperrebuild_ai_responses_status_total HTTP responses grouped by status class.",
        "# TYPE paperrebuild_ai_responses_status_total counter",
        f"paperrebuild_ai_responses_status_total{{class=\"2xx\"}} {int(m['responses_2xx'])}",
        f"paperrebuild_ai_responses_status_total{{class=\"4xx\"}} {int(m['responses_4xx'])}",
        f"paperrebuild_ai_responses_status_total{{class=\"5xx\"}} {int(m['responses_5xx'])}",
        f"paperrebuild_ai_payload_limit_413_total {int(m['responses_413'])}",
        f"paperrebuild_ai_request_duration_ms_total {m['duration_ms_total']:.2f}",
        "# HELP paperrebuild_ai_cache_hits_total Bounded LRU object cache hits.",
        "# TYPE paperrebuild_ai_cache_hits_total counter",
        f"paperrebuild_ai_cache_hits_total {int(cache['hits'])}",
        f"paperrebuild_ai_cache_misses_total {int(cache['misses'])}",
        f"paperrebuild_ai_cache_bytes {int(cache['currentBytes'])}",
        f"paperrebuild_ai_cache_entries {int(cache['entries'])}",
    ]
    return Response(content="\n".join(lines) + "\n", media_type="text/plain; version=0.0.4; charset=utf-8")
