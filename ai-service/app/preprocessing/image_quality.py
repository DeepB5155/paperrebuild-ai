"""Quantitative image quality assessment and actionable user warning generation."""

from __future__ import annotations

import cv2
import numpy as np

from app.preprocessing.background_removal import BackgroundEstimate
from app.preprocessing.models import PreprocessingConfig, QualityMetrics, QualityWarning


def _clamp01(value: float) -> float:
    return float(max(0.0, min(1.0, value)))


def assess_image_quality(
    rgb: np.ndarray,
    original_width: int,
    original_height: int,
    channels: int,
    color_mode: str,
    exif_orientation: int,
    perspective_skew_deg: float,
    perspective_distortion_score: float,
    perspective_corrected: bool,
    background: BackgroundEstimate,
    config: PreprocessingConfig,
) -> tuple[QualityMetrics, list[QualityWarning]]:
    """Compute blur, exposure, contrast, glare, shadow, and resolution metrics + warnings."""
    work_h, work_w = rgb.shape[:2]
    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)
    hsv = cv2.cvtColor(rgb, cv2.COLOR_RGB2HSV)

    # 1. Blur / sharpness via Variance of Laplacian
    lap_var = float(cv2.Laplacian(gray, cv2.CV_64F).var())
    sharpness_score = _clamp01(lap_var / max(config.blur_threshold * 2.5, 1.0))

    # 2. Exposure / dynamic range
    mean_brightness = float(np.mean(gray))
    underexposed_ratio = float(np.mean(gray < 35))
    overexposed_ratio = float(np.mean(gray > 245))
    brightness_center_penalty = abs(mean_brightness - 140.0) / 140.0
    exposure_score = _clamp01(1.0 - (0.55 * brightness_center_penalty + 0.9 * (underexposed_ratio + overexposed_ratio)))

    # 3. Contrast
    contrast_rms = float(np.std(gray))
    p5, p95 = np.percentile(gray, [5, 95])
    dynamic_range = float(p95 - p5)
    contrast_score = _clamp01(contrast_rms / max(config.min_contrast_rms * 2.0, 1.0))

    # 4. Glare (clipped specular hotspots: near-saturated brightness & very low color saturation)
    glare_mask = (hsv[:, :, 2] >= 250) & (hsv[:, :, 1] <= 20)
    glare_ratio = float(np.mean(glare_mask))
    glare_score = _clamp01(1.0 - (glare_ratio / max(config.max_glare_ratio * 2.5, 0.05)))

    # 5. Shadows / uneven lighting: evaluate spatial illumination spread within the bright
    #    region (paper) separately from backdrop contrast so a clean dark mat doesn't look like a shadow.
    bright_thresh, bright_mask = cv2.threshold(gray, 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
    fg_pixels = bright_mask > 0
    step_y = max(1, work_h // 4)
    step_x = max(1, work_w // 4)
    fg_tile_means: list[float] = []
    all_tile_means: list[float] = []
    for row in range(0, work_h, step_y):
        for col in range(0, work_w, step_x):
            tile = gray[row : row + step_y, col : col + step_x]
            if tile.size == 0:
                continue
            all_tile_means.append(float(np.mean(tile)))
            tile_fg = tile[fg_pixels[row : row + step_y, col : col + step_x]]
            if tile_fg.size >= max(16, int(tile.size * 0.25)):
                fg_tile_means.append(float(np.mean(tile_fg)))

    eval_means = fg_tile_means if len(fg_tile_means) >= 4 else all_tile_means
    shadow_imbalance = float((max(eval_means) - min(eval_means)) / 255.0) if eval_means else 0.0
    shadow_score = _clamp01(1.0 - (shadow_imbalance / max(config.max_shadow_imbalance * 2.0, 0.1)))

    # 6. Resolution adequacy
    min_dim = min(work_w, work_h)
    resolution_score = _clamp01(min_dim / max(float(config.min_dimension_warning_px * 2), 1.0))

    # Weighted overall score 0..100
    weighted = (
        0.25 * sharpness_score
        + 0.18 * exposure_score
        + 0.17 * contrast_score
        + 0.13 * glare_score
        + 0.12 * shadow_score
        + 0.08 * perspective_distortion_score
        + 0.07 * resolution_score
    )
    quality_score = round(_clamp01(weighted) * 100.0, 1)

    warnings: list[QualityWarning] = []
    if min_dim < config.min_dimension_warning_px:
        warnings.append(
            QualityWarning(
                code="LOW_RESOLUTION",
                severity="warning",
                metric="min_dimension_px",
                value=float(min_dim),
                threshold=float(config.min_dimension_warning_px),
                message=f"Image resolution ({work_w}x{work_h}) may be too low for crisp text and tear edges.",
                retake_suggestion="Move the camera closer or capture at higher resolution.",
            )
        )

    if lap_var < config.blur_threshold:
        warnings.append(
            QualityWarning(
                code="BLURRY_IMAGE",
                severity="warning" if lap_var >= config.blur_threshold * 0.4 else "critical",
                metric="blur_laplacian_variance",
                value=round(lap_var, 2),
                threshold=config.blur_threshold,
                message="Image appears soft or motion-blurred, which can degrade edge and OCR matching.",
                retake_suggestion="Steady the camera, tap to focus on the paper fibers, and retake under brighter light.",
            )
        )

    if underexposed_ratio > 0.35 or mean_brightness < 55.0:
        warnings.append(
            QualityWarning(
                code="UNDEREXPOSED",
                severity="warning",
                metric="mean_brightness",
                value=round(mean_brightness, 2),
                threshold=55.0,
                message="Photo is dark or underexposed; faint print and background separation may suffer.",
                retake_suggestion="Increase diffuse ambient lighting before capturing.",
            )
        )
    elif overexposed_ratio > 0.40 or mean_brightness > 235.0:
        warnings.append(
            QualityWarning(
                code="OVEREXPOSED",
                severity="warning",
                metric="overexposed_ratio",
                value=round(overexposed_ratio, 4),
                threshold=0.40,
                message="Highlights appear clipped or washed out, risking loss of paper edge detail.",
                retake_suggestion="Reduce direct flash or harsh overhead lighting.",
            )
        )

    if contrast_rms < config.min_contrast_rms:
        warnings.append(
            QualityWarning(
                code="LOW_CONTRAST",
                severity="warning",
                metric="contrast_rms",
                value=round(contrast_rms, 2),
                threshold=config.min_contrast_rms,
                message="Low contrast between paper foreground, ink, or background surface.",
                retake_suggestion="Place paper fragments on a contrasting matte surface (e.g., dark mat).",
            )
        )

    if glare_ratio > config.max_glare_ratio:
        warnings.append(
            QualityWarning(
                code="GLARE_DETECTED",
                severity="warning",
                metric="glare_ratio",
                value=round(glare_ratio, 4),
                threshold=config.max_glare_ratio,
                message="Specular glare detected on part of the image.",
                retake_suggestion="Turn off camera flash and angle light from the side to eliminate reflections.",
            )
        )

    if shadow_imbalance > config.max_shadow_imbalance:
        warnings.append(
            QualityWarning(
                code="UNEVEN_SHADOWS",
                severity="info",
                metric="shadow_imbalance",
                value=round(shadow_imbalance, 4),
                threshold=config.max_shadow_imbalance,
                message="Uneven shadows or lighting gradient detected across the frame.",
                retake_suggestion="Use even, indirect lighting from two sides to avoid cast shadows.",
            )
        )

    if perspective_skew_deg > config.max_perspective_skew_deg:
        warnings.append(
            QualityWarning(
                code="PERSPECTIVE_DISTORTION",
                severity="warning",
                metric="perspective_skew_deg",
                value=round(perspective_skew_deg, 2),
                threshold=config.max_perspective_skew_deg,
                message=f"Significant camera tilt/perspective skew (~{perspective_skew_deg:.1f} deg) detected.",
                retake_suggestion="Hold the camera directly parallel above the fragments for minimal distortion.",
            )
        )

    critical_count = sum(1 for w in warnings if w.severity == "critical")
    if quality_score < 45.0 or critical_count > 0:
        quality_status = "poor"
    elif quality_score < 72.0 or len(warnings) > 0:
        quality_status = "warning"
    else:
        quality_status = "good"

    metrics = QualityMetrics(
        original_width=original_width,
        original_height=original_height,
        working_width=work_w,
        working_height=work_h,
        channels=channels,
        color_mode=color_mode,
        exif_orientation=exif_orientation,
        blur_laplacian_variance=round(lap_var, 2),
        sharpness_score=round(sharpness_score, 4),
        mean_brightness=round(mean_brightness, 2),
        underexposed_ratio=round(underexposed_ratio, 4),
        overexposed_ratio=round(overexposed_ratio, 4),
        exposure_score=round(exposure_score, 4),
        contrast_rms=round(contrast_rms, 2),
        dynamic_range_p5_p95=round(dynamic_range, 2),
        contrast_score=round(contrast_score, 4),
        glare_ratio=round(glare_ratio, 4),
        glare_score=round(glare_score, 4),
        shadow_imbalance=round(shadow_imbalance, 4),
        shadow_score=round(shadow_score, 4),
        background_uniformity=background.background_uniformity,
        estimated_foreground_ratio=background.estimated_foreground_ratio,
        paper_background_contrast=background.paper_background_contrast,
        perspective_skew_deg=perspective_skew_deg,
        perspective_distortion_score=perspective_distortion_score,
        perspective_corrected=perspective_corrected,
        quality_score=quality_score,
        quality_status=quality_status,
    )
    return metrics, warnings
