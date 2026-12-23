"""Representative unit tests for Phase 6 deterministic preprocessing and quality diagnostics."""

from __future__ import annotations

import hashlib
import io

import cv2
import numpy as np
from PIL import Image, ImageDraw

from app.preprocessing import PREPROCESSING_VERSION, PreprocessingConfig, preprocess_image_bytes
from app.preprocessing.perspective import apply_homography_point


def _encode_png(arr: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(arr).save(buf, format="PNG")
    return buf.getvalue()


def _make_crisp_document_image(width: int = 800, height: int = 600) -> np.ndarray:
    """Create a synthetic dark-backdrop image containing a sharp textured white paper fragment."""
    canvas = np.full((height, width, 3), 38, dtype=np.uint8)
    img = Image.fromarray(canvas)
    draw = ImageDraw.Draw(img)
    # Paper region with dark printed lines and serif-like marks
    draw.rectangle((100, 80, width - 100, height - 80), fill=(242, 239, 232))
    for y in range(120, height - 110, 28):
        draw.rectangle((140, y, width - 150, y + 6), fill=(28, 30, 35))
        for x in range(150, width - 170, 36):
            draw.rectangle((x, y - 4, x + 14, y + 10), fill=(15, 18, 22))
    return np.array(img, dtype=np.uint8)


def _encode_jpeg_with_exif(arr: np.ndarray, orientation: int) -> bytes:
    img = Image.fromarray(arr)
    exif = Image.Exif()
    exif[0x0112] = orientation
    buf = io.BytesIO()
    img.save(buf, format="JPEG", quality=92, exif=exif.tobytes())
    return buf.getvalue()


def test_deterministic_reproducibility_and_original_hash_preservation() -> None:
    arr = _make_crisp_document_image()
    raw = _encode_png(arr)
    expected_sha = hashlib.sha256(raw).hexdigest()
    cfg = PreprocessingConfig(apply_perspective_correction=False)

    out1 = preprocess_image_bytes(raw, cfg)
    out2 = preprocess_image_bytes(raw, cfg)

    assert out1.report.algorithm_version == PREPROCESSING_VERSION
    assert out1.report.source_sha256 == expected_sha
    assert out1.working_sha256 == out2.working_sha256
    assert out1.report.config_hash == out2.report.config_hash
    assert out1.report.metrics == out2.report.metrics
    assert hashlib.sha256(raw).hexdigest() == expected_sha
    assert out1.report.metrics.quality_status == "good"
    assert out1.report.metrics.quality_score >= 70.0


def test_exif_orientations_and_coordinate_roundtrip() -> None:
    arr = _make_crisp_document_image(640, 480)
    # Mark unique pixel color at (120, 90) in unoriented space
    arr[90, 120] = [250, 10, 10]
    cfg = PreprocessingConfig(apply_perspective_correction=False)

    for orientation, expected_dims in [(1, (640, 480)), (3, (640, 480)), (6, (480, 640)), (8, (480, 640))]:
        raw = _encode_jpeg_with_exif(arr, orientation)
        out = preprocess_image_bytes(raw, cfg)
        tf = out.report.coordinate_transform

        assert (tf.oriented_width, tf.oriented_height) == expected_dims
        assert (tf.working_width, tf.working_height) == expected_dims
        assert tf.exif_orientation == orientation

        wx, wy = apply_homography_point(tf.original_to_working_matrix, 120.0, 90.0)
        rx, ry = apply_homography_point(tf.working_to_original_matrix, wx, wy)
        assert abs(rx - 120.0) < 1e-5
        assert abs(ry - 90.0) < 1e-5


def test_blurry_dark_glare_shadow_and_low_res_warnings() -> None:
    crisp = _make_crisp_document_image()

    # Blurry
    blurry = cv2.GaussianBlur(crisp, (25, 25), 7.0)
    blur_out = preprocess_image_bytes(_encode_png(blurry))
    blur_codes = {w.code for w in blur_out.report.warnings}
    assert "BLURRY_IMAGE" in blur_codes
    assert len(blur_out.report.retake_suggestions) > 0

    # Underexposed + low contrast
    dark = (crisp.astype(np.float32) * 0.14).astype(np.uint8)
    dark_out = preprocess_image_bytes(_encode_png(dark))
    dark_codes = {w.code for w in dark_out.report.warnings}
    assert "UNDEREXPOSED" in dark_codes
    assert "LOW_CONTRAST" in dark_codes

    # Glare hotspot
    glare = crisp.copy()
    glare[150:320, 200:480] = 255
    glare_out = preprocess_image_bytes(_encode_png(glare))
    assert "GLARE_DETECTED" in {w.code for w in glare_out.report.warnings}

    # Uneven shadow gradient
    grad = np.tile(np.linspace(0.25, 1.15, crisp.shape[1]), (crisp.shape[0], 1))[:, :, None]
    shadowed = np.clip(crisp.astype(np.float32) * grad, 0, 255).astype(np.uint8)
    shadow_out = preprocess_image_bytes(_encode_png(shadowed))
    assert "UNEVEN_SHADOWS" in {w.code for w in shadow_out.report.warnings}

    # Low resolution
    tiny = cv2.resize(crisp, (240, 180), interpolation=cv2.INTER_AREA)
    tiny_out = preprocess_image_bytes(_encode_png(tiny))
    assert "LOW_RESOLUTION" in {w.code for w in tiny_out.report.warnings}


def test_perspective_distortion_correction_and_coordinate_mapping() -> None:
    # Dark backdrop with skewed bright document quad (>2.5 deg tilt)
    canvas = np.full((600, 800, 3), 25, dtype=np.uint8)
    quad = np.array([[150, 110], [670, 75], [630, 500], [115, 460]], dtype=np.int32)
    cv2.fillPoly(canvas, [quad], (238, 236, 228))
    cv2.line(canvas, (190, 220), (590, 200), (30, 30, 30), 4)
    cv2.line(canvas, (180, 300), (585, 290), (30, 30, 30), 4)

    out = preprocess_image_bytes(_encode_png(canvas), PreprocessingConfig(apply_perspective_correction=True))
    assert out.report.metrics.perspective_skew_deg > 2.5
    assert out.report.metrics.perspective_corrected is True

    tf = out.report.coordinate_transform
    wx, wy = apply_homography_point(tf.original_to_working_matrix, 380.0, 280.0)
    rx, ry = apply_homography_point(tf.working_to_original_matrix, wx, wy)
    assert abs(rx - 380.0) < 1e-3
    assert abs(ry - 280.0) < 1e-3
