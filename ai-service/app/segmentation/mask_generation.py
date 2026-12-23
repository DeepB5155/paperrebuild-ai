"""Alpha mask generation, cropped fragment PNG encoding, and preview overlay rendering."""

from __future__ import annotations

import cv2
import numpy as np

from app.segmentation.models import BoundingBox, SegmentedFragmentMetadata

_OVERLAY_PALETTE = [
    (56, 189, 248),
    (52, 211, 153),
    (251, 191, 36),
    (244, 114, 182),
    (167, 139, 250),
    (248, 113, 113),
]


def encode_fragment_crop_and_mask(
    working_rgb: np.ndarray,
    full_mask: np.ndarray,
    bbox: BoundingBox,
) -> tuple[bytes, bytes]:
    """Create RGBA cutout PNG (transparent background) and grayscale mask PNG for one fragment."""
    x0, y0 = bbox.x, bbox.y
    x1, y1 = x0 + bbox.width, y0 + bbox.height

    rgb_crop = working_rgb[y0:y1, x0:x1]
    mask_crop = full_mask[y0:y1, x0:x1]

    # Encode 4-channel PNG (BGRA for OpenCV) preserving irregular torn-edge transparency.
    bgr_crop = cv2.cvtColor(rgb_crop, cv2.COLOR_RGB2BGR)
    bgra = np.dstack([bgr_crop, mask_crop])
    ok_img, encoded_img = cv2.imencode(".png", bgra, [cv2.IMWRITE_PNG_COMPRESSION, 6])
    ok_mask, encoded_mask = cv2.imencode(".png", mask_crop, [cv2.IMWRITE_PNG_COMPRESSION, 6])
    if not ok_img or not ok_mask:
        raise RuntimeError("Failed to encode fragment cutout or mask PNG.")
    return encoded_img.tobytes(), encoded_mask.tobytes()


def render_segmentation_overlay(
    working_rgb: np.ndarray,
    fragments_meta: list[SegmentedFragmentMetadata],
) -> bytes:
    """Render semi-transparent contours, bounding boxes, and fragment numbers onto preview image."""
    overlay = working_rgb.copy()
    mask_fill = working_rgb.copy()

    for idx, frag in enumerate(fragments_meta):
        color = _OVERLAY_PALETTE[idx % len(_OVERLAY_PALETTE)]
        pts = np.array(frag.source_polygon, dtype=np.int32).reshape(-1, 1, 2)
        if len(pts) >= 3:
            cv2.fillPoly(mask_fill, [pts], color)
            cv2.polylines(overlay, [pts], isClosed=True, color=color, thickness=3)

        b = frag.bounding_box
        cv2.rectangle(overlay, (b.x, b.y), (b.x + b.width, b.y + b.height), color, 1)
        label = f"F{frag.index:02d}"
        cv2.putText(
            overlay,
            label,
            (max(4, b.x + 6), max(22, b.y + 24)),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.7,
            color,
            2,
            cv2.LINE_AA,
        )

    blended = cv2.addWeighted(mask_fill, 0.22, overlay, 0.78, 0)
    bgr = cv2.cvtColor(blended, cv2.COLOR_RGB2BGR)
    ok, encoded = cv2.imencode(".png", bgr, [cv2.IMWRITE_PNG_COMPRESSION, 6])
    if not ok:
        raise RuntimeError("Failed to encode segmentation overlay PNG.")
    return encoded.tobytes()
