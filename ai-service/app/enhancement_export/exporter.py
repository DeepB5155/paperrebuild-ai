"""Deterministic PNG, JPG, and multi-page PDF exporter with optional overlays and provenance."""

from __future__ import annotations

import hashlib
import io
import time
from dataclasses import dataclass

import cv2
import numpy as np
from PIL import Image

from app.enhancement_export.models import (
    EXPORT_VERSION,
    OUTPUT_LABELS,
    ExportPackageResult,
    ExportPageInput,
    ExportPageProvenance,
    ExportSettings,
)

# Physical paper size presets in inches (portrait defaults)
_PAGE_INCHES: dict[str, tuple[float, float]] = {
    "a4": (8.27, 11.69),
    "letter": (8.5, 11.0),
}


@dataclass
class ExportFileBundle:
    """Encoded export binary alongside recorded source provenance and file digest."""

    result: ExportPackageResult
    file_bytes: bytes


def _apply_optional_overlays(rgba: np.ndarray, page: ExportPageInput, settings: ExportSettings) -> np.ndarray:
    """Apply user-selected diagnostic overlays to an export copy without altering source files."""
    if not (settings.include_boundaries or settings.include_confidence or settings.include_gaps):
        return rgba

    out = rgba.copy()
    h, w = out.shape[:2]

    if settings.include_gaps:
        gap_mask = out[:, :, 3] == 0
        if np.any(gap_mask):
            # Render transparent paper gaps with a light cool-cyan diagnostic tint on opaque overlay
            out[gap_mask] = (204, 241, 250, 140)

    if settings.include_boundaries or settings.include_confidence:
        bgr = cv2.cvtColor(out[:, :, :3], cv2.COLOR_RGB2BGR)
        alpha = out[:, :, 3]
        for box in page.fragment_boxes:
            x0 = max(0, box.x)
            y0 = max(0, box.y)
            x1 = min(w - 1, box.x + box.width)
            y1 = min(h - 1, box.y + box.height)
            color = (0, 215, 255) if box.is_locked else ((80, 200, 120) if box.confidence >= 0.8 else (0, 140, 255))
            if settings.include_boundaries and x1 > x0 and y1 > y0:
                cv2.rectangle(bgr, (x0, y0), (x1, y1), color, 2)
                alpha[y0 : y0 + 2, x0 : x1 + 1] = 255
                alpha[y1 - 1 : y1 + 1, x0 : x1 + 1] = 255
                alpha[y0 : y1 + 1, x0 : x0 + 2] = 255
                alpha[y0 : y1 + 1, x1 - 1 : x1 + 1] = 255
            if settings.include_confidence and x1 > x0 + 24:
                label = f"{box.fragment_code} {int(round(box.confidence * 100))}%"
                cv2.putText(
                    bgr,
                    label,
                    (x0 + 4, max(14, y0 + 16)),
                    cv2.FONT_HERSHEY_SIMPLEX,
                    0.45,
                    color,
                    1,
                    cv2.LINE_AA,
                )
        rgb = cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB)
        out = np.dstack([rgb, alpha])

    return out


def _fit_to_page_size(pil_rgba: Image.Image, page_size: str, dpi: int) -> Image.Image:
    """Scale and center canvas onto target paper sheet when A4 or Letter is selected."""
    if page_size not in _PAGE_INCHES:
        return pil_rgba
    w_in, h_in = _PAGE_INCHES[page_size]
    target_w = max(64, int(round(w_in * dpi)))
    target_h = max(64, int(round(h_in * dpi)))
    src_w, src_h = pil_rgba.size
    scale = min(target_w / max(1, src_w), target_h / max(1, src_h))
    resized_w = max(1, int(round(src_w * scale)))
    resized_h = max(1, int(round(src_h * scale)))
    resized = pil_rgba.resize((resized_w, resized_h), Image.Resampling.LANCZOS)

    sheet = Image.new("RGBA", (target_w, target_h), (0, 0, 0, 0))
    offset_x = (target_w - resized_w) // 2
    offset_y = (target_h - resized_h) // 2
    sheet.paste(resized, (offset_x, offset_y), resized)
    return sheet


def _flatten_to_rgb(pil_rgba: Image.Image, bg_rgb: tuple[int, int, int]) -> Image.Image:
    """Composite RGBA canvas cleanly onto opaque RGB backdrop for JPG or PDF pages."""
    bg = Image.new("RGB", pil_rgba.size, bg_rgb)
    bg.paste(pil_rgba, mask=pil_rgba.split()[3])
    return bg


def build_export_package(
    project_id: str,
    export_id: str,
    pages_input: list[ExportPageInput],
    loaded_images: dict[str, bytes],
    settings: ExportSettings | None = None,
) -> ExportFileBundle:
    """Generate deterministic PNG, JPG, or multi-page PDF export from immutable versions."""
    t0 = time.perf_counter()
    cfg = settings or ExportSettings()
    if not pages_input:
        raise ValueError("At least one rendered page version is required for export.")

    # Deterministic page ordering by (page_number, page_id)
    ordered_pages = sorted(pages_input, key=lambda p: (p.page_number, p.page_id))
    bg_rgb = (
        int(np.clip(cfg.jpg_background_rgb[0] if len(cfg.jpg_background_rgb) > 0 else 255, 0, 255)),
        int(np.clip(cfg.jpg_background_rgb[1] if len(cfg.jpg_background_rgb) > 1 else 255, 0, 255)),
        int(np.clip(cfg.jpg_background_rgb[2] if len(cfg.jpg_background_rgb) > 2 else 255, 0, 255)),
    )

    page_images_rgba: list[Image.Image] = []
    provenance_pages: list[ExportPageProvenance] = []

    for p in ordered_pages:
        if p.image_storage_key not in loaded_images:
            raise FileNotFoundError(f"Missing source image bytes for '{p.image_storage_key}'.")
        raw_bytes = loaded_images[p.image_storage_key]
        src_sha = hashlib.sha256(raw_bytes).hexdigest()

        pil_rgba = Image.open(io.BytesIO(raw_bytes)).convert("RGBA")
        arr = _apply_optional_overlays(np.array(pil_rgba, dtype=np.uint8), p, cfg)
        overlaid = Image.fromarray(arr)
        fitted = _fit_to_page_size(overlaid, cfg.page_size, cfg.dpi)
        page_images_rgba.append(fitted)

        provenance_pages.append(
            ExportPageProvenance(
                page_id=p.page_id,
                page_number=p.page_number,
                version_id=p.version_id,
                version_number=p.version_number,
                output_label=OUTPUT_LABELS.get(p.output_type, OUTPUT_LABELS["original"]),
                source_image_sha256=src_sha,
                rendered_width=fitted.size[0],
                rendered_height=fitted.size[1],
            )
        )

    out_buf = io.BytesIO()
    if cfg.format == "png":
        page_images_rgba[0].save(out_buf, format="PNG", compress_level=6, optimize=False, dpi=(cfg.dpi, cfg.dpi))
        ext, content_type = "png", "image/png"
    elif cfg.format == "jpg":
        rgb_img = _flatten_to_rgb(page_images_rgba[0], bg_rgb)
        rgb_img.save(out_buf, format="JPEG", quality=cfg.jpg_quality, optimize=False, dpi=(cfg.dpi, cfg.dpi))
        ext, content_type = "jpg", "image/jpeg"
    else:
        pdf_pages = [_flatten_to_rgb(im, (255, 255, 255)) for im in page_images_rgba]
        pdf_pages[0].save(
            out_buf,
            format="PDF",
            save_all=True,
            append_images=pdf_pages[1:],
            resolution=float(cfg.dpi),
            title=f"PaperRebuild AI Export ({OUTPUT_LABELS.get(cfg.output_type, 'Original')})",
            author="PaperRebuild AI",
        )
        ext, content_type = "pdf", "application/pdf"

    file_bytes = out_buf.getvalue()
    file_sha = hashlib.sha256(file_bytes).hexdigest()
    storage_key = f"projects/{project_id}/exports/{export_id}/reconstruction_{cfg.output_type}.{ext}"
    file_name = f"paperrebuild_{cfg.output_type}_{len(provenance_pages)}p.{ext}"

    elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    result = ExportPackageResult(
        export_version=EXPORT_VERSION,
        format=cfg.format,
        output_type=cfg.output_type,
        output_label=OUTPUT_LABELS.get(cfg.output_type, OUTPUT_LABELS["original"]),
        output_storage_key=storage_key,
        file_name=file_name,
        content_type=content_type,
        file_size_bytes=len(file_bytes),
        file_sha256=file_sha,
        page_count=len(provenance_pages),
        pages=provenance_pages,
        settings=cfg,
        processing_ms=elapsed_ms,
    )
    return ExportFileBundle(result=result, file_bytes=file_bytes)
