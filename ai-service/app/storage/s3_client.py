"""S3/MinIO object storage client with thread-safe bounded LRU image byte caching."""

from __future__ import annotations

from collections import OrderedDict
from functools import lru_cache
import threading
from typing import Protocol

import boto3
from botocore.config import Config

from app.config import Settings, get_settings


class ObjectStorageProtocol(Protocol):
    """Minimal object storage interface for testability."""

    def get_object_bytes(self, object_key: str) -> bytes: ...

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None: ...


class S3ObjectStorage:
    """Path-style S3 client targeting the private MinIO bucket with bounded LRU caching."""

    def __init__(self, settings: Settings) -> None:
        self._bucket = settings.storage_bucket
        self._max_cache_bytes = max(0, settings.image_cache_max_bytes)
        self._max_cache_entry_bytes = min(self._max_cache_bytes, 16 * 1024 * 1024)
        self._lock = threading.RLock()
        self._cache: OrderedDict[str, bytes] = OrderedDict()
        self._cache_bytes = 0
        self.cache_hits = 0
        self.cache_misses = 0

        self._client = boto3.client(
            "s3",
            endpoint_url=settings.storage_endpoint,
            aws_access_key_id=settings.storage_access_key,
            aws_secret_access_key=settings.storage_secret_key,
            region_name="us-east-1",
            config=Config(signature_version="s3v4", s3={"addressing_style": "path"}),
        )

    def _cache_get(self, key: str) -> bytes | None:
        if self._max_cache_bytes <= 0:
            return None
        with self._lock:
            val = self._cache.get(key)
            if val is not None:
                self._cache.move_to_end(key)
                self.cache_hits += 1
                return val
            self.cache_misses += 1
            return None

    def _cache_put(self, key: str, data: bytes) -> None:
        size = len(data)
        if self._max_cache_bytes <= 0 or size > self._max_cache_entry_bytes:
            return
        with self._lock:
            if key in self._cache:
                self._cache_bytes -= len(self._cache.pop(key))
            while self._cache and (self._cache_bytes + size) > self._max_cache_bytes:
                _, evicted = self._cache.popitem(last=False)
                self._cache_bytes -= len(evicted)
            self._cache[key] = data
            self._cache_bytes += size

    def get_cache_stats(self) -> dict[str, int]:
        with self._lock:
            return {
                "hits": self.cache_hits,
                "misses": self.cache_misses,
                "entries": len(self._cache),
                "currentBytes": self._cache_bytes,
                "maxBytes": self._max_cache_bytes,
            }

    def get_object_bytes(self, object_key: str) -> bytes:
        """Download full bytes for an object key (using bounded thread-safe LRU cache)."""
        cached = self._cache_get(object_key)
        if cached is not None:
            return cached
        resp = self._client.get_object(Bucket=self._bucket, Key=object_key)
        data = resp["Body"].read()
        self._cache_put(object_key, data)
        return data

    def put_object_bytes(self, object_key: str, data: bytes, content_type: str = "image/png") -> None:
        """Upload derived image bytes under a new deterministic key and refresh cache."""
        self._client.put_object(
            Bucket=self._bucket,
            Key=object_key,
            Body=data,
            ContentType=content_type,
        )
        self._cache_put(object_key, data)


@lru_cache
def get_object_storage() -> ObjectStorageProtocol:
    """Provide cached MinIO/S3 storage instance."""
    return S3ObjectStorage(get_settings())
