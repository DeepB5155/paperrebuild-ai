"""Object storage adapters for the PaperRebuild AI service."""

from app.storage.s3_client import ObjectStorageProtocol, S3ObjectStorage, get_object_storage

__all__ = ["ObjectStorageProtocol", "S3ObjectStorage", "get_object_storage"]
