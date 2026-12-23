"""Deterministic image decoding, EXIF orientation normalization, and thumbnail encoding."""

from __future__ import annotations

from dataclasses import dataclass
import hashlib
import io

import cv2
import numpy as np
from PIL import Image, ImageOps


EXIF_ORIENTATION_TAG = 0x0112


@dataclass(frozen=True)
class LoadedImageData:
    """Decoded original properties and EXIF-oriented RGB working raster."""

    source_sha256: str
    original_width: int
    original_height: int
    original_color_mode: str
    channels: int
    exif_orientation: int
    oriented_rgb: np.ndarray
    exif_matrix: np.ndarray
    operations: list[str]


def compute_sha256(raw_bytes: bytes) -> str:
    """Return lowercase hexadecimal SHA-256 digest for immutable source bytes."""
    return hashlib.sha256(raw_bytes).hexdigest()


def build_exif_matrix(orientation: int, width: int, height: int) -> np.ndarray:
    """Return exact 3x3 affine matrix mapping original (x, y) to EXIF-oriented (x', y')."""
    w = float(max(width - 1, 0))
    h = float(max(height - 1, 0))
    matrices = {
        1: [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]],
        2: [[-1.0, 0.0, w], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]],
        3: [[-1.0, 0.0, w], [0.0, -1.0, h], [0.0, 0.0, 1.0]],
        4: [[1.0, 0.0, 0.0], [0.0, -1.0, h], [0.0, 0.0, 1.0]],
        5: [[0.0, 1.0, 0.0], [1.0, 0.0, 0.0], [0.0, 0.0, 1.0]],
        6: [[0.0, -1.0, h], [1.0, 0.0, 0.0], [0.0, 0.0, 1.0]],
        7: [[0.0, -1.0, h], [-1.0, 0.0, w], [0.0, 0.0, 1.0]],
        8: [[0.0, 1.0, 0.0], [-1.0, 0.0, w], [0.0, 0.0, 1.0]],
    }
    return np.array(matrices.get(orientation, matrices[1]), dtype=np.float64)


def decode_and_normalize_image(
    raw_bytes: bytes,
    apply_exif_orientation: bool = True,
    normalize_color_space: bool = True,
) -> LoadedImageData:
    """Decode uploaded image bytes cleanly without altering the source bytes."""
    if not raw_bytes:
        raise ValueError("Uploaded image payload is empty.")

    source_sha256 = compute_sha256(raw_bytes)
    with Image.open(io.BytesIO(raw_bytes)) as img:
        img.load()
        original_width, original_height = img.size
        original_mode = img.mode or "RGB"
        exif = img.getexif()
        orientation = int(exif.get(EXIF_ORIENTATION_TAG, 1) or 1)
        if orientation not in range(1, 9):
            orientation = 1

        operations = [f"decode:{img.format or 'UNKNOWN'}:{original_mode}"]

        if apply_exif_orientation and orientation != 1:
            oriented_img = ImageOps.exif_transpose(img)
            exif_matrix = build_exif_matrix(orientation, original_width, original_height)
            operations.append(f"exif_orient:{orientation}")
        else:
            oriented_img = img
            exif_matrix = build_exif_matrix(1, original_width, original_height)

        if normalize_color_space:
            if oriented_img.mode == "RGBA":
                # Composite onto pure white paper-safe backdrop so alpha pixels never turn black.
                background = Image.new("RGBA", oriented_img.size, (255, 255, 255, 255))
                composed = Image.alpha_composite(background, oriented_img)
                rgb_img = composed.convert("RGB")
                operations.append("color_normalize:RGBA->sRGB")
            elif oriented_img.mode != "RGB":
                rgb_img = oriented_img.convert("RGB")
                operations.append(f"color_normalize:{oriented_img.mode}->sRGB")
            else:
                rgb_img = oriented_img
        else:
            rgb_img = oriented_img.convert("RGB") if oriented_img.mode != "RGB" else oriented_img

        oriented_rgb = np.array(rgb_img, dtype=np.uint8)
        channels = oriented_rgb.shape[2] if oriented_rgb.ndim == 3 else 1

    return LoadedImageData(
        source_sha256=source_sha256,
        original_width=original_width,
        original_height=original_height,
        original_color_mode=original_mode,
        channels=channels,
        exif_orientation=orientation,
        oriented_rgb=oriented_rgb,
        exif_matrix=exif_matrix,
        operations=operations,
    )


def resize_preserving_aspect(rgb: np.ndarray, max_dim: int) -> np.ndarray:
    """Resize RGB image so its longest side fits within max_dim while preserving aspect ratio."""
    h, w = rgb.shape[:2]
    longest = max(w, h)
    if longest <= max_dim or longest == 0:
        return rgb.copy()
    scale = max_dim / float(longest)
    new_w = max(1, int(round(w * scale)))
    new_h = max(1, int(round(h * scale)))
    return cv2.resize(rgb, (new_w, new_h), interpolation=cv2.INTER_AREA)


def encode_deterministic_png(rgb: np.ndarray) -> bytes:
    """Encode an RGB NumPy array deterministically as lossless PNG bytes."""
    bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
    ok, encoded = cv2.imencode(".png", bgr, [cv2.IMWRITE_PNG_COMPRESSION, 6])
    if not ok:
        raise RuntimeError("Failed to encode PNG output.")
    return encoded.tobytes()
