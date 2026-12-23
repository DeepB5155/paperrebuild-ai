"""Phase 8 OCR engine wrapper and text orientation utilities."""

from app.ocr.paddle_engine import PaddleOcrEngine, get_ocr_engine
from app.ocr.text_detection import run_masked_fragment_ocr

__all__ = ["PaddleOcrEngine", "get_ocr_engine", "run_masked_fragment_ocr"]
