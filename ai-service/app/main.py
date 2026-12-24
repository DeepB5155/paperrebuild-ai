"""FastAPI entrypoint for the PaperRebuild AI service."""

import logging
import threading
import time
import uuid

from fastapi import FastAPI, Request
from fastapi.responses import JSONResponse

from app.api.document_intelligence import router as document_intelligence_router
from app.api.enhancement_export import router as enhancement_export_router
from app.api.evaluation import router as evaluation_router
from app.api.features import router as features_router
from app.api.health import router as health_router
from app.api.large_scale import router as large_scale_router
from app.api.matching import router as matching_router
from app.api.multipage import router as multipage_router
from app.api.processing import router as processing_router
from app.api.reconstruction import router as reconstruction_router
from app.api.rendering import router as rendering_router
from app.api.restoration_content import router as restoration_content_router
from app.api.segmentation import router as segmentation_router
from app.api.v2 import router as v2_router
from app.config import get_settings
from app.logging_config import configure_logging, correlation_id_var

settings = get_settings()
configure_logging(settings.ai_log_level)
logger = logging.getLogger(__name__)

_METRICS_LOCK = threading.Lock()
_METRICS = {
    "requests_total": 0,
    "responses_2xx": 0,
    "responses_4xx": 0,
    "responses_413": 0,
    "responses_5xx": 0,
    "duration_ms_total": 0.0,
}


def get_ai_http_metrics() -> dict[str, float]:
    with _METRICS_LOCK:
        return dict(_METRICS)


def _record_http_metric(status_code: int, elapsed_ms: float) -> None:
    with _METRICS_LOCK:
        _METRICS["requests_total"] += 1
        _METRICS["duration_ms_total"] += max(0.0, elapsed_ms)
        if status_code == 413:
            _METRICS["responses_413"] += 1
        if 200 <= status_code < 300:
            _METRICS["responses_2xx"] += 1
        elif 400 <= status_code < 500:
            _METRICS["responses_4xx"] += 1
        elif status_code >= 500:
            _METRICS["responses_5xx"] += 1


def create_app() -> FastAPI:
    """Construct and configure the FastAPI application."""
    application = FastAPI(
        title="PaperRebuild AI Service",
        version=settings.service_version,
        description="Internal AI processing service for PaperRebuild AI (Phase 1 foundation).",
    )

    @application.middleware("http")
    async def request_size_limit_middleware(request: Request, call_next):
        raw_len = request.headers.get("content-length")
        if raw_len:
            try:
                if int(raw_len) > settings.max_request_body_bytes:
                    _record_http_metric(413, 0.0)
                    return JSONResponse(
                        status_code=413,
                        content={
                            "errorCode": "RESOURCE_LIMIT_EXCEEDED",
                            "message": f"Request payload exceeds {settings.max_request_body_bytes} byte limit.",
                            "correlationId": correlation_id_var.get(),
                        },
                    )
            except ValueError:
                pass
        return await call_next(request)

    @application.middleware("http")
    async def correlation_id_middleware(request: Request, call_next):
        incoming_id = request.headers.get("X-Correlation-ID", "").strip()
        correlation_id = incoming_id or str(uuid.uuid4())
        token = correlation_id_var.set(correlation_id)
        t0 = time.perf_counter()
        status_code = 500
        try:
            response = await call_next(request)
            status_code = response.status_code
            response.headers["X-Correlation-ID"] = correlation_id
            return response
        finally:
            if request.url.path != "/metrics":
                _record_http_metric(status_code, (time.perf_counter() - t0) * 1000.0)
            correlation_id_var.reset(token)

    @application.exception_handler(Exception)
    async def unhandled_exception_handler(request: Request, exc: Exception) -> JSONResponse:
        logger.exception("Unhandled AI service error on %s %s", request.method, request.url.path)
        return JSONResponse(
            status_code=500,
            content={
                "errorCode": "AI_INTERNAL_ERROR",
                "message": "An unexpected error occurred in the AI service.",
                "correlationId": correlation_id_var.get(),
            },
        )

    application.include_router(health_router)
    application.include_router(processing_router)
    application.include_router(segmentation_router)
    application.include_router(v2_router)
    application.include_router(features_router)
    application.include_router(matching_router)
    application.include_router(reconstruction_router)
    application.include_router(rendering_router)
    application.include_router(enhancement_export_router)
    application.include_router(evaluation_router)
    application.include_router(multipage_router)
    application.include_router(restoration_content_router)
    application.include_router(large_scale_router)
    application.include_router(document_intelligence_router)
    return application


app = create_app()
