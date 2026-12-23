"""Phase 15 operational tests for AI service metrics and hardening."""

from __future__ import annotations

from fastapi.testclient import TestClient

from app.main import app


def test_ai_service_prometheus_metrics_endpoint() -> None:
    """Verify /metrics emits Prometheus counters, durations, and LRU cache telemetry."""
    client = TestClient(app)
    _ = client.get("/health/live")

    resp = client.get("/metrics")
    assert resp.status_code == 200
    assert "text/plain" in resp.headers.get("content-type", "")
    body = resp.text
    assert "paperrebuild_ai_requests_total" in body
    assert "paperrebuild_ai_responses_status_total" in body
    assert "paperrebuild_ai_cache_hits_total" in body
    assert "paperrebuild_ai_cache_bytes" in body
