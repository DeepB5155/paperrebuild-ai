"""Smoke tests for PaperRebuild AI service health endpoints."""

from fastapi.testclient import TestClient

from app.api import health as health_module
from app.main import app

client = TestClient(app)


def test_liveness_returns_healthy_and_correlation_id() -> None:
    response = client.get("/health/live", headers={"X-Correlation-ID": "test-corr-123"})
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "healthy"
    assert body["service"] == "paperrebuild-ai"
    assert body["correlationId"] == "test-corr-123"
    assert response.headers["X-Correlation-ID"] == "test-corr-123"


def test_readiness_returns_200_when_dependencies_are_healthy(monkeypatch) -> None:
    async def ok_redis(_settings):
        return {"status": "healthy", "durationMs": 1.2}

    async def ok_storage(_settings):
        return {"status": "healthy", "durationMs": 2.4, "configured": True}

    monkeypatch.setattr(health_module, "check_redis", ok_redis)
    monkeypatch.setattr(health_module, "check_storage", ok_storage)

    response = client.get("/health/ready")
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "healthy"
    assert body["dependencies"]["redis"]["status"] == "healthy"
    assert body["dependencies"]["storage"]["status"] == "healthy"


def test_readiness_returns_503_when_dependency_unhealthy(monkeypatch) -> None:
    async def fail_redis(_settings):
        return {"status": "unhealthy", "durationMs": 5.0, "error": "ConnectionError"}

    async def ok_storage(_settings):
        return {"status": "healthy", "durationMs": 2.0, "configured": True}

    monkeypatch.setattr(health_module, "check_redis", fail_redis)
    monkeypatch.setattr(health_module, "check_storage", ok_storage)

    response = client.get("/health/ready")
    assert response.status_code == 503
    assert response.json()["status"] == "unhealthy"
