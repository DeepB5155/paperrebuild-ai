"""Offline local Ollama vision-model text recovery (DISABLED / COMMENTED OUT AT ALL CALL SITES FOR NOW).

To re-enable later, uncomment the Ollama blocks in:
- docker-compose.yml
- ai-service/app/config.py
- ai-service/app/document_intelligence/__init__.py
- ai-service/app/api/document_intelligence.py
- backend DocumentIntelligence DTOs, abstractions, client, service, controller
- frontend documentIntelligence types/API and ResultPreviewExportPage.tsx
"""

from __future__ import annotations

import base64
import io
import json
import time
from typing import Any

import httpx
from PIL import Image
from pydantic import BaseModel, Field

from app.config import get_settings

DISCLAIMER_TEXT = "AI-suggested transcript — not original verified text. Review before relying on any completion."


class LocalLlmStatusResult(BaseModel):
    """Availability status of the local Ollama daemon and configured vision model."""

    available: bool
    model_ready: bool
    base_url: str
    configured_model: str
    installed_models: list[str] = Field(default_factory=list)
    setup_hint: str


class TextRecoveryChangeItem(BaseModel):
    """Single word/phrase completion suggested by the local vision model."""

    original_snippet: str = ""
    suggested_text: str = ""
    reason: str = ""
    confidence: str = "medium"


class LocalTextRecoveryResult(BaseModel):
    """Non-destructive AI-suggested transcript returned alongside untouched OCR & pixels."""

    available: bool
    model_used: str
    original_ocr_text: str
    recovered_text: str
    changes: list[TextRecoveryChangeItem] = Field(default_factory=list)
    disclaimer: str = DISCLAIMER_TEXT
    original_pixels_modified: bool = False
    error_message: str | None = None
    processing_ms: float = 0.0


def _model_matches(configured: str, installed: list[str]) -> bool:
    cfg = configured.strip().lower()
    if not cfg:
        return False
    for name in installed:
        low = name.strip().lower()
        if low == cfg or (":" not in cfg and low.startswith(f"{cfg}:")):
            return True
    return False


def _prepare_image_b64(image_bytes: bytes, max_dim: int = 1280) -> str:
    """Flatten transparent PNG onto white paper and resize within max_dim for fast local inference."""
    img = Image.open(io.BytesIO(image_bytes)).convert("RGBA")
    bg = Image.new("RGBA", img.size, (255, 255, 255, 255))
    rgb = Image.alpha_composite(bg, img).convert("RGB")
    w, h = rgb.size
    if max(w, h) > max_dim:
        scale = float(max_dim) / float(max(w, h))
        rgb = rgb.resize((max(16, int(round(w * scale))), max(16, int(round(h * scale)))), Image.Resampling.LANCZOS)
    buf = io.BytesIO()
    rgb.save(buf, format="JPEG", quality=88)
    return base64.b64encode(buf.getvalue()).decode("ascii")


def _extract_json_payload(raw_text: str) -> dict[str, Any]:
    """Parse strict or fenced JSON from model message content."""
    txt = raw_text.strip()
    if txt.startswith("```"):
        lines = txt.splitlines()
        if len(lines) >= 3:
            txt = "\n".join(lines[1:-1]).strip()
            if txt.lower().startswith("json"):
                txt = txt[4:].strip()
    try:
        parsed = json.loads(txt)
        return parsed if isinstance(parsed, dict) else {}
    except json.JSONDecodeError:
        start = txt.find("{")
        end = txt.rfind("}")
        if start >= 0 and end > start:
            try:
                parsed = json.loads(txt[start : end + 1])
                return parsed if isinstance(parsed, dict) else {}
            except json.JSONDecodeError:
                return {}
        return {}


def check_local_llm_status(
    *,
    base_url: str | None = None,
    model_name: str | None = None,
    timeout_seconds: float = 2.0,
) -> LocalLlmStatusResult:
    """Probe local Ollama HTTP server without requiring any API key or cloud account."""
    settings = get_settings()
    url = (base_url or settings.ollama_base_url).rstrip("/")
    model = model_name or settings.ollama_model
    setup_cmd = f"ollama pull {model}"

    try:
        with httpx.Client(timeout=timeout_seconds) as client:
            resp = client.get(f"{url}/api/tags")
        if resp.status_code != 200:
            return LocalLlmStatusResult(
                available=False,
                model_ready=False,
                base_url=url,
                configured_model=model,
                installed_models=[],
                setup_hint=f"Local Ollama responded with HTTP {resp.status_code}. Ensure Ollama is running and execute: {setup_cmd}",
            )
        data = resp.json()
        models = [str(m.get("name", "")) for m in (data.get("models") or []) if m.get("name")]
        ready = _model_matches(model, models)
        hint = (
            f"Ready with local model '{model}' (offline, no API key required)."
            if ready
            else f"Ollama is running, but '{model}' is not installed yet. Run: {setup_cmd}"
        )
        return LocalLlmStatusResult(
            available=True,
            model_ready=ready,
            base_url=url,
            configured_model=model,
            installed_models=models,
            setup_hint=hint,
        )
    except Exception:
        return LocalLlmStatusResult(
            available=False,
            model_ready=False,
            base_url=url,
            configured_model=model,
            installed_models=[],
            setup_hint=f"Install Ollama from https://ollama.com/download (no login/API key), then run: {setup_cmd}",
        )


def recover_text_with_local_llm(
    *,
    image_bytes: bytes,
    ocr_text: str = "",
    model_override: str | None = None,
    base_url: str | None = None,
    timeout_seconds: float | None = None,
) -> LocalTextRecoveryResult:
    """Ask a local Ollama vision model to suggest completions for torn/damaged words."""
    t0 = time.perf_counter()
    settings = get_settings()
    url = (base_url or settings.ollama_base_url).rstrip("/")
    model = (model_override or settings.ollama_model).strip()
    timeout = float(timeout_seconds if timeout_seconds is not None else settings.ollama_timeout_seconds)

    status_res = check_local_llm_status(base_url=url, model_name=model, timeout_seconds=2.5)
    if not status_res.available or not status_res.model_ready:
        return LocalTextRecoveryResult(
            available=False,
            model_used=model,
            original_ocr_text=ocr_text,
            recovered_text=ocr_text,
            error_message=status_res.setup_hint,
            processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
        )

    img_b64 = _prepare_image_b64(image_bytes)
    prompt = (
        "You are assisting with reading a reconstructed torn document photo.\n"
        "Carefully inspect the image and the rough OCR draft below.\n"
        "Rules:\n"
        "1. Preserve every clearly readable word verbatim (do not paraphrase or summarize).\n"
        "2. Only complete clearly cut, blurred, or split letters/words across torn seams (put inferred letters in brackets when unsure, or mark unreadable words as [?]).\n"
        "3. Return ONLY valid JSON matching this exact schema:\n"
        '{"recovered_text": "...", "changes": [{"original_snippet": "...", "suggested_text": "...", "reason": "...", "confidence": "high|medium|low"}]}\n\n'
        f"Rough OCR draft:\n{ocr_text or '(no OCR draft available)'}"
    )

    payload = {
        "model": model,
        "stream": False,
        "format": "json",
        "messages": [
            {
                "role": "user",
                "content": prompt,
                "images": [img_b64],
            }
        ],
        "options": {"temperature": 0.1},
    }

    try:
        with httpx.Client(timeout=timeout) as client:
            resp = client.post(f"{url}/api/chat", json=payload)
    except httpx.TimeoutException:
        return LocalTextRecoveryResult(
            available=True,
            model_used=model,
            original_ocr_text=ocr_text,
            recovered_text=ocr_text,
            error_message=f"Local Ollama model '{model}' timed out after {int(timeout)}s.",
            processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
        )
    except Exception as exc:
        return LocalTextRecoveryResult(
            available=False,
            model_used=model,
            original_ocr_text=ocr_text,
            recovered_text=ocr_text,
            error_message=f"Unable to reach local Ollama server: {exc}",
            processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
        )

    if resp.status_code != 200:
        return LocalTextRecoveryResult(
            available=True,
            model_used=model,
            original_ocr_text=ocr_text,
            recovered_text=ocr_text,
            error_message=f"Ollama returned HTTP {resp.status_code}: {resp.text[:200]}",
            processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
        )

    raw_content = str(((resp.json().get("message") or {}).get("content")) or "").strip()
    parsed = _extract_json_payload(raw_content)
    recovered = str(parsed.get("recovered_text") or "").strip() or raw_content or ocr_text

    changes: list[TextRecoveryChangeItem] = []
    for item in parsed.get("changes") or []:
        if not isinstance(item, dict):
            continue
        conf = str(item.get("confidence") or "medium").lower()
        if conf not in ("high", "medium", "low"):
            conf = "medium"
        changes.append(
            TextRecoveryChangeItem(
                original_snippet=str(item.get("original_snippet") or ""),
                suggested_text=str(item.get("suggested_text") or ""),
                reason=str(item.get("reason") or ""),
                confidence=conf,
            )
        )

    return LocalTextRecoveryResult(
        available=True,
        model_used=model,
        original_ocr_text=ocr_text,
        recovered_text=recovered,
        changes=changes,
        disclaimer=DISCLAIMER_TEXT,
        original_pixels_modified=False,
        processing_ms=round((time.perf_counter() - t0) * 1000.0, 2),
    )
