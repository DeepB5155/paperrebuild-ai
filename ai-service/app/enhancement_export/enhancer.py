"""Conventional document image enhancement and strictly opt-in labeled AI gap fill."""

from __future__ import annotations

import hashlib
import io
import time
from dataclasses import dataclass

import cv2
import numpy as np
from PIL import Image

from app.enhancement_export.models import (
    ENHANCEMENT_VERSION,
    OUTPUT_LABELS,
    EnhancementReport,
    EnhancementSettings,
    GeneratedRegionBox,
)


@dataclass
class EnhancementBundle:
    """In-memory derivative PNG bytes alongside provenance metadata."""

    report: EnhancementReport
    enhanced_png_bytes: bytes
    ai_fill_png_bytes: bytes | None


def _encode_rgba_png(rgba: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(rgba).save(buf, format="PNG", compress_level=6, optimize=False)
    return buf.getvalue()


def enhance_reconstruction_image(
    original_png_bytes: bytes,
    source_version_id: str,
    settings: EnhancementSettings | None = None,
) -> EnhancementBundle:
    """Apply conventional cleanup to an RGBA original composite without modifying original pixels."""
    t0 = time.perf_counter()
    cfg = settings or EnhancementSettings()
    source_sha = hashlib.sha256(original_png_bytes).hexdigest()

    pil_img = Image.open(io.BytesIO(original_png_bytes)).convert("RGBA")
    orig_rgba = np.array(pil_img, dtype=np.uint8)
    h, w = orig_rgba.shape[:2]
    alpha = orig_rgba[:, :, 3]
    fg_mask = alpha > 0

    work_bgr = cv2.cvtColor(orig_rgba[:, :, :3], cv2.COLOR_RGB2BGR)

    if np.any(fg_mask):
        # 1. Mild denoise first so contrast/sharpen don't amplify sensor grain
        if cfg.denoise_strength > 0.01:
            h_param = max(2.0, min(10.0, cfg.denoise_strength * 8.0))
            denoised = cv2.fastNlMeansDenoisingColored(work_bgr, None, h_param, h_param, 7, 15)
            blend = float(np.clip(cfg.denoise_strength, 0.0, 1.0))
            work_bgr = cv2.addWeighted(denoised, blend, work_bgr, 1.0 - blend, 0.0)

        # 2. Color normalization (gray-world gain clamped gently over foreground paper pixels)
        if cfg.color_normalization:
            fg_pixels = work_bgr[fg_mask].astype(np.float32)
            means = fg_pixels.mean(axis=0)
            avg = float(means.mean())
            gains = np.clip(avg / np.maximum(means, 1.0), 0.85, 1.18)
            balanced = np.clip(work_bgr.astype(np.float32) * gains, 0, 255).astype(np.uint8)
            work_bgr = cv2.addWeighted(balanced, 0.55, work_bgr, 0.45, 0.0)

        # 3. Lighting normalization (CLAHE on LAB L-channel blended cleanly over foreground)
        if cfg.lighting_normalization:
            lab = cv2.cvtColor(work_bgr, cv2.COLOR_BGR2LAB)
            clahe = cv2.createCLAHE(clipLimit=1.8, tileGridSize=(8, 8))
            l_norm = clahe.apply(lab[:, :, 0])
            lab[:, :, 0] = cv2.addWeighted(l_norm, 0.45, lab[:, :, 0], 0.55, 0.0)
            work_bgr = cv2.cvtColor(lab, cv2.COLOR_LAB2BGR)

        # 4. Background paper cleanup + contrast adjustment
        if cfg.background_cleanup:
            gray = cv2.cvtColor(work_bgr, cv2.COLOR_BGR2GRAY)
            paper_mask = fg_mask & (gray >= 185)
            if np.any(paper_mask):
                cleaned = work_bgr.copy()
                cleaned[paper_mask] = np.clip(cleaned[paper_mask].astype(np.int32) + 12, 0, 255).astype(np.uint8)
                work_bgr = cleaned

        if abs(cfg.contrast_gain - 1.0) > 1e-3:
            mean_val = float(work_bgr[fg_mask].mean())
            contrasted = np.clip((work_bgr.astype(np.float32) - mean_val) * cfg.contrast_gain + mean_val, 0, 255).astype(
                np.uint8
            )
            work_bgr = contrasted

        # 5. Unsharp mask sharpening
        if cfg.sharpen_amount > 0.01:
            blurred = cv2.GaussianBlur(work_bgr, (0, 0), 1.2)
            work_bgr = cv2.addWeighted(work_bgr, 1.0 + cfg.sharpen_amount * 0.8, blurred, -(cfg.sharpen_amount * 0.8), 0.0)

    enh_rgb = cv2.cvtColor(work_bgr, cv2.COLOR_BGR2RGB)
    # Keep missing gaps strictly transparent matching original alpha channel
    enh_rgb[~fg_mask] = 0
    enhanced_rgba = np.dstack([enh_rgb, alpha])
    enhanced_bytes = _encode_rgba_png(enhanced_rgba)
    enhanced_sha = hashlib.sha256(enhanced_bytes).hexdigest()

    # Optional Opt-in AI-generated fill derivative (NEVER enabled by default)
    ai_fill_bytes: bytes | None = None
    ai_fill_sha: str | None = None
    generated_regions: list[GeneratedRegionBox] = []
    generated_pixel_count = 0
    ruled_lines_restored_count = 0

    if cfg.enable_ai_fill:
        fill_bgr = work_bgr.copy()
        # Fill transparent exterior with median foreground paper color first so Telea inpaint never bleeds black (0,0,0)!
        if np.any(fg_mask):
            paper_med = np.median(fill_bgr[fg_mask], axis=0).astype(np.uint8)
            fill_bgr[~fg_mask] = paper_med
        gap_mask = np.where(fg_mask, np.uint8(0), np.uint8(255))
        # Restrict gap fill to active content bounding box if any foreground exists so whole empty borders aren't hallucinated
        fg_y, fg_x = np.where(fg_mask)
        if len(fg_x) > 0:
            x0, x1 = int(fg_x.min()), int(fg_x.max()) + 1
            y0, y1 = int(fg_y.min()), int(fg_y.max()) + 1
            scoped_gap = np.zeros_like(gap_mask)
            scoped_gap[y0:y1, x0:x1] = gap_mask[y0:y1, x0:x1]
            # In clean_output mode, only fill narrow interior gaps enclosed between paper segments (never outer voids)
            if cfg.clean_output:
                fg_left = np.maximum.accumulate(fg_mask, axis=1)
                fg_right = np.maximum.accumulate(fg_mask[:, ::-1], axis=1)[:, ::-1]
                fg_top = np.maximum.accumulate(fg_mask, axis=0)
                fg_bot = np.maximum.accumulate(fg_mask[::-1, :], axis=0)[::-1, :]
                enclosed = (fg_left & fg_right) | (fg_top & fg_bot)
                dist_to_paper = cv2.distanceTransform(scoped_gap, cv2.DIST_L2, 5)
                scoped_gap = np.where((scoped_gap > 0) & enclosed & (dist_to_paper <= 18.0), np.uint8(255), np.uint8(0))
        else:
            scoped_gap = gap_mask

        generated_pixel_count = int(np.count_nonzero(scoped_gap))
        inpaint_mask = scoped_gap
        if generated_pixel_count > 0:
            # Deterministic Navier-Stokes / Telea inpaint strictly confined to scoped gap pixels
            roi_bgr = cv2.inpaint(fill_bgr, inpaint_mask, 5, cv2.INPAINT_TELEA)
            fill_bgr[inpaint_mask > 0] = roi_bgr[inpaint_mask > 0]

            # Option 1: Reconnect genuine ruled lines & match paper grain strictly inside gap pixels
            if cfg.restore_ruled_lines or cfg.restore_paper_grain:
                from app.enhancement_export.ruled_line_restore import restore_ruled_lines_and_grain

                fill_bgr, ruled_lines_restored_count = restore_ruled_lines_and_grain(
                    fill_bgr,
                    fg_mask,
                    inpaint_mask,
                    restore_ruled_lines=cfg.restore_ruled_lines,
                    restore_paper_grain=cfg.restore_paper_grain,
                )

            # Record explicit bounding regions of generated fill & optionally draw annotation overlays
            num_labels, _, stats, _ = cv2.connectedComponentsWithStats(inpaint_mask, connectivity=8)
            for lbl in range(1, num_labels):
                bx, by, bw, bh, area = [int(v) for v in stats[lbl]]
                if area < 4:
                    continue
                generated_regions.append(GeneratedRegionBox(x=bx, y=by, width=bw, height=bh, pixel_count=area))
                if not cfg.clean_output:
                    cv2.rectangle(fill_bgr, (bx, by), (bx + bw - 1, by + bh - 1), (0, 165, 255), 2)
                    if bw >= 50 and bh >= 16:
                        cv2.putText(
                            fill_bgr,
                            "AI FILL",
                            (bx + 4, by + 13),
                            cv2.FONT_HERSHEY_SIMPLEX,
                            0.4,
                            (0, 140, 255),
                            1,
                            cv2.LINE_AA,
                        )

        if not cfg.clean_output:
            # Always stamp visible provenance label banner on audit AI fill derivative
            cv2.rectangle(fill_bgr, (0, 0), (w, 24), (146, 64, 14), -1)
            cv2.putText(
                fill_bgr,
                cfg.ai_fill_label_text[:60],
                (8, 17),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.48,
                (254, 243, 199),
                1,
                cv2.LINE_AA,
            )

        fill_alpha = np.where((fg_mask | (scoped_gap > 0)), np.uint8(255), np.uint8(0))
        if not cfg.clean_output:
            fill_alpha[:24, :] = 255
        fill_rgb = cv2.cvtColor(fill_bgr, cv2.COLOR_BGR2RGB)
        ai_fill_rgba = np.dstack([fill_rgb, fill_alpha])
        ai_fill_bytes = _encode_rgba_png(ai_fill_rgba)
        ai_fill_sha = hashlib.sha256(ai_fill_bytes).hexdigest()

    elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    report = EnhancementReport(
        enhancement_version=ENHANCEMENT_VERSION,
        output_label=OUTPUT_LABELS["enhanced"],
        source_version_id=source_version_id,
        source_original_sha256=source_sha,
        enhanced_sha256=enhanced_sha,
        ai_fill_enabled=cfg.enable_ai_fill,
        ai_fill_output_label=OUTPUT_LABELS["ai_fill"] if cfg.enable_ai_fill else None,
        ai_fill_sha256=ai_fill_sha,
        generated_regions=generated_regions,
        generated_pixel_count=generated_pixel_count,
        generated_area_ratio=round(generated_pixel_count / max(1, w * h), 4),
        ruled_lines_restored_count=ruled_lines_restored_count,
        settings=cfg,
        processing_ms=elapsed_ms,
    )
    return EnhancementBundle(report=report, enhanced_png_bytes=enhanced_bytes, ai_fill_png_bytes=ai_fill_bytes)
