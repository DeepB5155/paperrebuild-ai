"""Pluggable PaddleOCR engine wrapper supporting PaddleOCR ONNX (PP-OCRv4) and native backends."""

from __future__ import annotations

from functools import lru_cache
import logging
from typing import Any

import numpy as np

logger = logging.getLogger(__name__)


class PaddleOcrEngine:
    """Lazy-initialized OCR engine outputting normalized (box, text, confidence) tuples."""

    def __init__(self) -> None:
        self._backend_name = "unavailable"
        self._engine: Any = None
        self._init_error: str | None = None
        self._initialized = False

    def _ensure_initialized(self) -> None:
        if self._initialized:
            return
        self._initialized = True

        # Prefer official PaddleOCR ONNX PP-OCRv4 weights via rapidocr_onnxruntime for fast CPU execution
        # without requiring CUDA or heavy runtime downloads.
        try:
            from rapidocr_onnxruntime import RapidOCR  # type: ignore

            self._engine = RapidOCR()
            self._backend_name = "paddleocr_onnx_ppocrv4"
            return
        except Exception as exc:
            logger.warning("RapidOCR ONNX runtime unavailable: %s", exc)
            self._init_error = str(exc)

        try:
            from paddleocr import PaddleOCR  # type: ignore

            self._engine = PaddleOCR(use_angle_cls=True, lang="en", show_log=False)
            self._backend_name = "paddleocr_native"
            return
        except Exception as exc:
            self._init_error = str(exc)
            self._backend_name = "unavailable"

    @property
    def backend_name(self) -> str:
        self._ensure_initialized()
        return self._backend_name

    @property
    def is_available(self) -> bool:
        self._ensure_initialized()
        return self._engine is not None

    @property
    def init_error(self) -> str | None:
        self._ensure_initialized()
        return self._init_error

    def recognize(self, bgr_image: np.ndarray) -> list[tuple[list[list[float]], str, float]]:
        """Run detection + recognition returning [(box_4pts, text, confidence), ...]."""
        self._ensure_initialized()
        if self._engine is None:
            raise RuntimeError(self._init_error or "No OCR runtime available.")

        if self._backend_name == "paddleocr_onnx_ppocrv4":
            raw_res, _ = self._engine(bgr_image)
            if not raw_res:
                return []
            normalized: list[tuple[list[list[float]], str, float]] = []
            for item in raw_res:
                box, text, conf = item[0], str(item[1]), float(item[2])
                pts = [[round(float(pt[0]), 2), round(float(pt[1]), 2)] for pt in box]
                normalized.append((pts, text, conf))
            return normalized

        # Native paddleocr signature
        raw_native = self._engine.ocr(bgr_image, cls=True)
        normalized = []
        for page_items in raw_native or []:
            for entry in page_items or []:
                box, (text, conf) = entry[0], entry[1]
                pts = [[round(float(pt[0]), 2), round(float(pt[1]), 2)] for pt in box]
                normalized.append((pts, str(text), float(conf)))
        return normalized


@lru_cache
def get_ocr_engine() -> PaddleOcrEngine:
    """Return cached OCR engine instance."""
    return PaddleOcrEngine()
