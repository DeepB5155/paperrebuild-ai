"""Opt-in derivative restoration producing separately labeled images & explicit generated-region masks."""

from __future__ import annotations

import hashlib
import io
import time
from dataclasses import dataclass

import cv2
import numpy as np
from PIL import Image

from app.restoration_content.content_understanding import detect_degraded_regions_in_image
from app.restoration_content.models import (
    PHASE17_VERSION,
    GeneratedRestorationRegion,
    RestorationDerivativeReport,
    RestorationSettings,
)


@dataclass
class RestorationBundle:
    """In-memory derivative image bytes, generated-region mask PNG bytes, and provenance report."""

    report: RestorationDerivativeReport
    restored_png_bytes: bytes
    mask_png_bytes: bytes


def _encode_png(arr: np.ndarray) -> bytes:
    buf = io.BytesIO()
    Image.fromarray(arr).save(buf, format="PNG", compress_level=6, optimize=False)
    return buf.getvalue()


def apply_opt_in_restoration(
    original_png_bytes: bytes,
    source_version_id: str,
    settings: RestorationSettings,
) -> RestorationBundle:
    """Apply explicit opt-in restoration to a separate copy while generating a pixel mask of changes.

    Raises ValueError unless both enable_restoration and explicit_user_consent are True.
    Authoritative original_png_bytes is hashed and NEVER mutated.
    """
    if not settings.enable_restoration or not settings.explicit_user_consent:
        raise ValueError(
            "Explicit user consent (enable_restoration=true and explicit_user_consent=true) "
            "is required before generating a restored derivative."
        )

    started = time.perf_counter()
    source_sha = hashlib.sha256(original_png_bytes).hexdigest()

    with Image.open(io.BytesIO(original_png_bytes)) as img:
        rgba = np.array(img.convert("RGBA"), dtype=np.uint8)

    h, w = rgba.shape[:2]
    alpha = rgba[:, :, 3]
    fg_mask = alpha > 0
    rgb = rgba[:, :, :3].copy()
    work_bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)

    # Track every single pixel modified or synthesized by restoration operations
    changed_mask = np.zeros((h, w), dtype=np.uint8)
    mask_vis = np.zeros((h, w, 4), dtype=np.uint8)
    regions: list[GeneratedRestorationRegion] = []
    allowed_ids = set(settings.target_region_ids) if settings.target_region_ids else None

    detected = detect_degraded_regions_in_image(rgb, (fg_mask.astype(np.uint8) * 255))
    if np.any(fg_mask):
        fg_lab = cv2.cvtColor(rgb, cv2.COLOR_RGB2LAB).astype(np.float32)
        paper_l = float(np.percentile(fg_lab[:, :, 0][fg_mask], 80))

        for idx, reg in enumerate(detected, start=1):
            if allowed_ids is not None and reg.region_id not in allowed_ids:
                continue

            x0, y0 = max(0, reg.x), max(0, reg.y)
            x1, y1 = min(w, reg.x + reg.width), min(h, reg.y + reg.height)
            if x1 <= x0 or y1 <= y0:
                continue

            roi_fg = fg_mask[y0:y1, x0:x1]
            if not np.any(roi_fg):
                continue

            if reg.kind == "stain_discoloration" and settings.normalize_stains:
                roi_bgr = work_bgr[y0:y1, x0:x1].copy()
                # Lift local discolored paper toward clean surrounding luminance while preserving dark ink strokes
                roi_gray = cv2.cvtColor(roi_bgr, cv2.COLOR_BGR2GRAY)
                light_paper = roi_fg & (roi_gray >= 115)
                if np.any(light_paper):
                    lifted = cv2.convertScaleAbs(roi_bgr, alpha=1.10, beta=14)
                    roi_bgr[light_paper] = cv2.addWeighted(lifted, 0.55, roi_bgr, 0.45, 0.0)[light_paper]
                    work_bgr[y0:y1, x0:x1] = roi_bgr
                    px_cnt = int(np.count_nonzero(light_paper))
                    changed_mask[y0:y1, x0:x1][light_paper] = 255
                    # Amber highlight in generated-region mask
                    mask_vis[y0:y1, x0:x1][light_paper] = [245, 158, 11, 210]
                    regions.append(
                        GeneratedRestorationRegion(
                            region_id=f"rest-{idx}",
                            kind="stain_normalization",
                            x=x0,
                            y=y0,
                            width=x1 - x0,
                            height=y1 - y0,
                            pixel_count=px_cnt,
                            confidence=reg.confidence,
                            annotation_label="STAIN NORMALIZED",
                        )
                    )

            elif reg.kind == "fold_crease" and settings.smooth_fold_creases:
                roi_bgr = work_bgr[y0:y1, x0:x1].copy()
                smoothed = cv2.bilateralFilter(roi_bgr, d=5, sigmaColor=24, sigmaSpace=24)
                roi_gray = cv2.cvtColor(roi_bgr, cv2.COLOR_BGR2GRAY)
                crease_px = roi_fg & (roi_gray >= 85)
                if np.any(crease_px):
                    roi_bgr[crease_px] = cv2.addWeighted(smoothed, 0.65, roi_bgr, 0.35, 0.0)[crease_px]
                    work_bgr[y0:y1, x0:x1] = roi_bgr
                    px_cnt = int(np.count_nonzero(crease_px))
                    changed_mask[y0:y1, x0:x1][crease_px] = 255
                    # Sky highlight in generated-region mask
                    mask_vis[y0:y1, x0:x1][crease_px] = [56, 189, 248, 210]
                    regions.append(
                        GeneratedRestorationRegion(
                            region_id=f"rest-{idx}",
                            kind="crease_smoothing",
                            x=x0,
                            y=y0,
                            width=x1 - x0,
                            height=y1 - y0,
                            pixel_count=px_cnt,
                            confidence=reg.confidence,
                            annotation_label="CREASE SMOOTHED",
                        )
                    )

            elif reg.kind == "faded_low_contrast" and settings.recover_faded_text:
                lab = cv2.cvtColor(work_bgr[y0:y1, x0:x1], cv2.COLOR_BGR2LAB)
                clahe = cv2.createCLAHE(clipLimit=2.2, tileGridSize=(6, 6))
                l_enh = clahe.apply(lab[:, :, 0])
                lab[:, :, 0] = cv2.addWeighted(l_enh, 0.55, lab[:, :, 0], 0.45, 0.0)
                rec_bgr = cv2.cvtColor(lab, cv2.COLOR_LAB2BGR)
                work_bgr[y0:y1, x0:x1][roi_fg] = rec_bgr[roi_fg]
                px_cnt = int(np.count_nonzero(roi_fg))
                changed_mask[y0:y1, x0:x1][roi_fg] = 255
                mask_vis[y0:y1, x0:x1][roi_fg] = [168, 85, 247, 175]
                regions.append(
                    GeneratedRestorationRegion(
                        region_id=f"rest-{idx}",
                        kind="contrast_recovery",
                        x=x0,
                        y=y0,
                        width=x1 - x0,
                        height=y1 - y0,
                        pixel_count=px_cnt,
                        confidence=min(0.85, max(0.55, paper_l / 255.0)),
                        annotation_label="CONTRAST RECOVERED",
                    )
                )

    # Scoped missing-gap inpainting strictly inside active foreground bounds
    final_alpha = alpha.copy()
    if settings.restore_missing_gaps and np.any(fg_mask):
        fg_y, fg_x = np.where(fg_mask)
        gx0, gx1 = int(fg_x.min()), int(fg_x.max()) + 1
        gy0, gy1 = int(fg_y.min()), int(fg_y.max()) + 1
        gap_mask = np.zeros((h, w), dtype=np.uint8)
        gap_mask[gy0:gy1, gx0:gx1] = np.where(~fg_mask[gy0:gy1, gx0:gx1], np.uint8(255), np.uint8(0))
        if int(np.count_nonzero(gap_mask)) > 0:
            inpainted = cv2.inpaint(work_bgr, gap_mask, 5, cv2.INPAINT_TELEA)
            work_bgr[gap_mask > 0] = inpainted[gap_mask > 0]
            final_alpha[gap_mask > 0] = 255
            changed_mask[gap_mask > 0] = 255
            # Rose highlight in generated-region mask
            mask_vis[gap_mask > 0] = [244, 63, 94, 220]

            num_lbl, _, stats_lbl, _ = cv2.connectedComponentsWithStats(gap_mask, connectivity=8)
            next_idx = len(regions) + 1
            for lbl in range(1, num_lbl):
                bx, by, bw, bh, area = [int(v) for v in stats_lbl[lbl]]
                if area < 4:
                    continue
                regions.append(
                    GeneratedRestorationRegion(
                        region_id=f"rest-gap-{next_idx}",
                        kind="missing_gap_fill",
                        x=bx,
                        y=by,
                        width=bw,
                        height=bh,
                        pixel_count=area,
                        confidence=0.62,
                        annotation_label="GENERATED GAP FILL",
                    )
                )
                next_idx += 1

    # Draw clear border annotations + banner on restored derivative (NEVER on original)
    for r in regions:
        cv2.rectangle(work_bgr, (r.x, r.y), (r.x + r.width - 1, r.y + r.height - 1), (0, 165, 255), 2)
        if r.width >= 60 and r.height >= 18:
            cv2.putText(
                work_bgr,
                r.annotation_label[:22],
                (r.x + 3, min(h - 4, r.y + 13)),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.38,
                (0, 140, 255),
                1,
                cv2.LINE_AA,
            )

    banner_h = min(24, h)
    if banner_h >= 12:
        cv2.rectangle(work_bgr, (0, 0), (w, banner_h), (146, 64, 14), -1)
        cv2.putText(
            work_bgr,
            settings.restoration_label_text[:64],
            (8, min(banner_h - 5, 17)),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.45,
            (254, 243, 199),
            1,
            cv2.LINE_AA,
        )
        final_alpha[:banner_h, :] = 255

    rest_rgb = cv2.cvtColor(work_bgr, cv2.COLOR_BGR2RGB)
    restored_rgba = np.dstack([rest_rgb, final_alpha])
    restored_bytes = _encode_png(restored_rgba)
    mask_bytes = _encode_png(mask_vis)

    gen_pixels = int(np.count_nonzero(changed_mask))
    report = RestorationDerivativeReport(
        algorithm_version=PHASE17_VERSION,
        output_label="Restored derivative (opt-in)",
        source_version_id=source_version_id,
        source_original_sha256=source_sha,
        restored_sha256=hashlib.sha256(restored_bytes).hexdigest(),
        mask_sha256=hashlib.sha256(mask_bytes).hexdigest(),
        explicit_consent_recorded=True,
        preserved_original_unmodified=True,
        generated_regions=regions,
        generated_pixel_count=gen_pixels,
        generated_area_ratio=round(gen_pixels / max(1, w * h), 4),
        settings=settings,
        processing_ms=round((time.perf_counter() - started) * 1000.0, 2),
    )
    return RestorationBundle(report=report, restored_png_bytes=restored_bytes, mask_png_bytes=mask_bytes)
