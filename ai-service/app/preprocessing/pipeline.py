"""End-to-end deterministic Phase 6 preprocessing pipeline."""

from __future__ import annotations

from dataclasses import dataclass
import hashlib
import time

import numpy as np

from app.preprocessing.background_removal import estimate_paper_background
from app.preprocessing.image_loader import (
    decode_and_normalize_image,
    encode_deterministic_png,
    resize_preserving_aspect,
)
from app.preprocessing.image_quality import assess_image_quality
from app.preprocessing.models import (
    PREPROCESSING_VERSION,
    CoordinateTransform,
    PreprocessingConfig,
    QualityReport,
)
from app.preprocessing.perspective import estimate_perspective


@dataclass(frozen=True)
class PreprocessingOutput:
    """Derived artifacts and versioned diagnostics produced from an immutable upload."""

    report: QualityReport
    working_png_bytes: bytes
    preview_png_bytes: bytes
    thumbnail_png_bytes: bytes
    working_sha256: str


def preprocess_image_bytes(
    raw_bytes: bytes,
    config: PreprocessingConfig | None = None,
) -> PreprocessingOutput:
    """Run deterministic EXIF normalization, quality diagnostics, coordinate mapping, and previews."""
    started = time.perf_counter()
    cfg = config or PreprocessingConfig()

    loaded = decode_and_normalize_image(
        raw_bytes,
        apply_exif_orientation=cfg.apply_exif_orientation,
        normalize_color_space=cfg.normalize_color_space,
    )
    oriented_h, oriented_w = loaded.oriented_rgb.shape[:2]

    persp = estimate_perspective(
        loaded.oriented_rgb,
        apply_correction=cfg.apply_perspective_correction,
        min_skew_deg=cfg.perspective_min_skew_deg,
    )
    working_rgb = persp.working_rgb
    working_h, working_w = working_rgb.shape[:2]

    operations = list(loaded.operations)
    if persp.corrected:
        operations.append(f"perspective_warp:{oriented_w}x{oriented_h}->{working_w}x{working_h}")

    orig_to_work = persp.oriented_to_working_matrix @ loaded.exif_matrix
    work_to_orig = np.linalg.inv(orig_to_work)

    background = estimate_paper_background(working_rgb)
    metrics, warnings = assess_image_quality(
        rgb=working_rgb,
        original_width=loaded.original_width,
        original_height=loaded.original_height,
        channels=loaded.channels,
        color_mode=loaded.original_color_mode,
        exif_orientation=loaded.exif_orientation,
        perspective_skew_deg=persp.skew_deg,
        perspective_distortion_score=persp.distortion_score,
        perspective_corrected=persp.corrected,
        background=background,
        config=cfg,
    )

    working_png = encode_deterministic_png(working_rgb)
    preview_png = encode_deterministic_png(resize_preserving_aspect(working_rgb, cfg.preview_max_dim))
    thumbnail_png = encode_deterministic_png(resize_preserving_aspect(working_rgb, cfg.thumbnail_max_dim))

    elapsed_ms = round((time.perf_counter() - started) * 1000.0, 2)
    retake_suggestions = list(dict.fromkeys(w.retake_suggestion for w in warnings))

    report = QualityReport(
        algorithm_version=PREPROCESSING_VERSION,
        config_hash=cfg.config_hash(),
        source_sha256=loaded.source_sha256,
        metrics=metrics,
        warnings=warnings,
        retake_suggestions=retake_suggestions,
        coordinate_transform=CoordinateTransform(
            original_width=loaded.original_width,
            original_height=loaded.original_height,
            exif_orientation=loaded.exif_orientation,
            oriented_width=oriented_w,
            oriented_height=oriented_h,
            working_width=working_w,
            working_height=working_h,
            original_to_working_matrix=orig_to_work.tolist(),
            working_to_original_matrix=work_to_orig.tolist(),
            operations=operations,
        ),
        processing_ms=elapsed_ms,
    )

    return PreprocessingOutput(
        report=report,
        working_png_bytes=working_png,
        preview_png_bytes=preview_png,
        thumbnail_png_bytes=thumbnail_png,
        working_sha256=hashlib.sha256(working_png).hexdigest(),
    )
