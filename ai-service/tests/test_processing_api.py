"""API and worker tests for Phase 6 preprocessing endpoints."""

from __future__ import annotations

import hashlib
import io
import json

from fastapi.testclient import TestClient
import numpy as np
from PIL import Image

from app.config import Settings
from app.main import app
from app.storage import get_object_storage
from app.workers.job_worker import JobWorker


class InMemoryStorage:
    """Fake MinIO storage keeping track of reads and writes separately."""

    def __init__(self) -> None:
        self.objects: dict[str, bytes] = {}
        self.content_types: dict[str, str] = {}

    def get_object_bytes(self, object_key: str) -> bytes:
        if object_key not in self.objects:
            raise KeyError(object_key)
        return self.objects[object_key]

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None:
        self.objects[object_key] = data
        self.content_types[object_key] = content_type


class FakeRedis:
    """Minimal Redis stub for worker envelope test."""

    def set(self, *args, **kwargs) -> None:
        pass

    def blpop(self, *args, **kwargs):
        return None


def _sample_png_bytes() -> bytes:
    arr = np.full((520, 680, 3), 235, dtype=np.uint8)
    arr[50:470, 60:620:24] = 25
    buf = io.BytesIO()
    Image.fromarray(arr).save(buf, format="PNG")
    return buf.getvalue()


def test_analyze_endpoint_preserves_original_and_maps_coordinates() -> None:
    storage = InMemoryStorage()
    original_key = "projects/p1/uploads/u1/original.png"
    raw = _sample_png_bytes()
    sha = hashlib.sha256(raw).hexdigest()
    storage.objects[original_key] = raw

    app.dependency_overrides[get_object_storage] = lambda: storage
    try:
        client = TestClient(app)
        resp = client.post(
            "/api/v1/preprocessing/analyze",
            json={
                "upload_id": "u1",
                "project_id": "p1",
                "storage_key": original_key,
                "expected_sha256": sha,
            },
        )
        assert resp.status_code == 200
        body = resp.json()
        assert body["source_storage_key"] == original_key
        assert body["working_storage_key"].endswith("/preprocessed/v1/working.png")
        assert body["preview_storage_key"].endswith("/preprocessed/v1/preview.png")
        assert body["thumbnail_storage_key"].endswith("/preprocessed/v1/thumbnail.png")
        # Original bytes unchanged
        assert storage.objects[original_key] == raw
        assert hashlib.sha256(storage.objects[original_key]).hexdigest() == sha
        # Derived assets written
        assert body["working_storage_key"] in storage.objects
        assert body["preview_storage_key"] in storage.objects
        assert body["thumbnail_storage_key"] in storage.objects

        map_resp = client.post(
            "/api/v1/preprocessing/map-coordinates",
            json={
                "coordinate_transform": body["report"]["coordinate_transform"],
                "direction": "working_to_original",
                "x": 100.0,
                "y": 120.0,
            },
        )
        assert map_resp.status_code == 200
        assert "x" in map_resp.json() and "y" in map_resp.json()

        # Checksum mismatch protection
        bad_resp = client.post(
            "/api/v1/preprocessing/analyze",
            json={
                "upload_id": "u1",
                "project_id": "p1",
                "storage_key": original_key,
                "expected_sha256": "0" * 64,
            },
        )
        assert bad_resp.status_code == 409
    finally:
        app.dependency_overrides.clear()


def test_worker_handles_upload_preprocessing_job() -> None:
    storage = InMemoryStorage()
    original_key = "projects/p2/uploads/u2/original.png"
    storage.objects[original_key] = _sample_png_bytes()

    worker = JobWorker(settings=Settings(), redis_client=FakeRedis(), storage=storage)
    payload = json.dumps({
        "jobId": "job-pre-1",
        "jobType": "upload_preprocessing",
        "correlationId": "corr-pre-1",
        "payload": {
            "upload_id": "u2",
            "project_id": "p2",
            "storage_key": original_key,
        },
    })
    res = worker.handle_raw_message(payload)
    assert res["status"] == "completed"
    assert "projects/p2/uploads/u2/preprocessed/v1/thumbnail.png" in storage.objects
