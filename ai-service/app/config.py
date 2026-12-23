"""Environment-driven settings for the PaperRebuild AI service and worker."""

from functools import lru_cache
from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    """Application settings loaded from environment variables."""

    model_config = SettingsConfigDict(env_file=".env", extra="ignore")

    service_name: str = "paperrebuild-ai"
    service_version: str = "0.1.0"
    app_env: str = "development"
    ai_log_level: str = "INFO"

    redis_url: str = "redis://localhost:6379/0"
    storage_endpoint: str = "http://localhost:9000"
    storage_bucket: str = "paperrebuild-private"
    storage_access_key: str = ""
    storage_secret_key: str = ""

    worker_queue_name: str = "paperrebuild:jobs"
    worker_partition_queues: list[str] = [
        "paperrebuild:jobs:interactive",
        "paperrebuild:jobs:default",
        "paperrebuild:jobs:large_scale",
    ]
    worker_poll_interval_seconds: int = 2
    worker_max_concurrency: int = 4
    health_check_timeout_seconds: float = 2.5

    # Phase 14 / Phase 18 resource limits & bounded caching
    image_cache_max_bytes: int = 128 * 1024 * 1024
    max_request_body_bytes: int = 64 * 1024 * 1024
    max_fragments_per_job: int = 2000
    job_timeout_seconds: float = 180.0

    # Local offline Ollama vision-model text recovery (disabled for now — uncomment to re-enable)
    # ollama_base_url: str = "http://host.docker.internal:11434"
    # ollama_model: str = "qwen2.5vl:3b"
    # ollama_timeout_seconds: float = 90.0


@lru_cache
def get_settings() -> Settings:
    """Return cached application settings."""
    return Settings()
