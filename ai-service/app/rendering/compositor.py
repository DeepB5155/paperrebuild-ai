"""Deterministic original-pixel compositor, provenance tracker, and validator."""

from __future__ import annotations

import hashlib
import io
import math
import time
from dataclasses import dataclass, field

import cv2
import numpy as np
from PIL import Image

from app.rendering.models import (
    COORDINATE_CONVENTION,
    RENDERER_VERSION,
    FragmentProvenanceRecord,
    OriginalPixelRenderReport,
    OverlapConflictItem,
    PixelProvenanceSummary,
    RenderCanvasSpec,
    RenderConfig,
    RenderFragmentInput,
    RenderUnplacedInput,
    RenderValidationReport,
    ValidationCheckItem,
)
from app.rendering.seamless import (
    SeamLayer,
    build_seamless_rgba_composite,
    crop_rgba_to_content,
    rotate_rgba_cardinal_upright,
    stitch_component_composites,
    stitch_multiseed_region_growing,
)


@dataclass
class RenderCompositeBundle:
    """In-memory rendered assets alongside full per-pixel provenance tables."""

    report: OriginalPixelRenderReport
    original_png_bytes: bytes
    preview_png_bytes: bytes
    owner_index_map: np.ndarray  # int32 (H, W); -1 means missing gap / transparent
    source_x_map: np.ndarray  # int32 (H, W); -1 means background
    source_y_map: np.ndarray  # int32 (H, W); -1 means background
    ordered_fragments: list[RenderFragmentInput]
    seamless_png_bytes: bytes | None = None
    assembly_step_frames: list[tuple[str, str, str, bytes, dict[str, float]]] = field(default_factory=list)


def _decode_png_rgba(image_bytes: bytes, mask_bytes: bytes | None) -> tuple[np.ndarray, np.ndarray]:
    """Decode cutout pixels as BGRA and binary foreground mask (0 or 255)."""
    arr = np.frombuffer(image_bytes, dtype=np.uint8)
    img = cv2.imdecode(arr, cv2.IMREAD_UNCHANGED)
    if img is None:
        raise ValueError("Unable to decode fragment image bytes.")

    if img.ndim == 2:
        bgr = cv2.cvtColor(img, cv2.COLOR_GRAY2BGR)
        alpha = np.full(img.shape[:2], 255, dtype=np.uint8)
    elif img.shape[2] == 4:
        bgr = img[:, :, :3]
        alpha = img[:, :, 3]
    else:
        bgr = img[:, :, :3]
        alpha = np.full(img.shape[:2], 255, dtype=np.uint8)

    h, w = bgr.shape[:2]
    if mask_bytes:
        m_arr = np.frombuffer(mask_bytes, dtype=np.uint8)
        m_img = cv2.imdecode(m_arr, cv2.IMREAD_GRAYSCALE)
        if m_img is not None:
            if m_img.shape[:2] != (h, w):
                m_img = cv2.resize(m_img, (w, h), interpolation=cv2.INTER_NEAREST)
            mask = np.where(m_img > 127, np.uint8(255), np.uint8(0))
        else:
            mask = np.where(alpha > 127, np.uint8(255), np.uint8(0))
    else:
        mask = np.where(alpha > 127, np.uint8(255), np.uint8(0))

    bgra = np.dstack([bgr, mask])
    return bgra, mask


def _encode_deterministic_png(rgba: np.ndarray) -> bytes:
    """Encode RGBA image deterministically so identical renders yield matching SHA-256."""
    buf = io.BytesIO()
    Image.fromarray(rgba).save(buf, format="PNG", compress_level=6, optimize=False)
    return buf.getvalue()


def build_canvas_affine_2x3(
    x: float,
    y: float,
    rotation_deg: float,
    scale: float,
    min_x: float,
    min_y: float,
    render_scale: float = 1.0,
) -> np.ndarray:
    """Build 2x3 OpenCV affine matrix mapping local cutout (x, y) to rendered raster (px, py)."""
    rad = math.radians(rotation_deg)
    c, s = math.cos(rad) * scale * render_scale, math.sin(rad) * scale * render_scale
    tx = (x - min_x) * render_scale
    ty = (y - min_y) * render_scale
    return np.array([[c, -s, tx], [s, c, ty]], dtype=np.float64)


def _compute_corner_oob_count(
    frag_w: int,
    frag_h: int,
    mat_2x3: np.ndarray,
    canvas_w: int,
    canvas_h: int,
    target_w: float | None = None,
    target_h: float | None = None,
) -> int:
    """Count fragment corners projecting outside rendered raster or target page dimensions."""
    corners = np.array(
        [[0.0, 0.0, 1.0], [frag_w, 0.0, 1.0], [frag_w, frag_h, 1.0], [0.0, frag_h, 1.0]],
        dtype=np.float64,
    )
    projected = corners @ mat_2x3.T
    bound_w = min(float(canvas_w), float(target_w)) if target_w else float(canvas_w)
    bound_h = min(float(canvas_h), float(target_h)) if target_h else float(canvas_h)
    return sum(
        1
        for px, py in projected
        if px < -1.0 or py < -1.0 or px > bound_w + 1.0 or py > bound_h + 1.0
    )


def trace_canvas_pixel(bundle: RenderCompositeBundle, cx: int, cy: int) -> dict[str, object] | None:
    """Trace any rendered visible pixel (cx, cy) back to source fragment, upload ID, checksum, and pixel."""
    h, w = bundle.owner_index_map.shape
    if cx < 0 or cy < 0 or cx >= w or cy >= h:
        return None
    owner_idx = int(bundle.owner_index_map[cy, cx])
    if owner_idx < 0:
        return None
    frag = bundle.ordered_fragments[owner_idx]
    return {
        "fragment_id": frag.fragment_id,
        "fragment_code": frag.fragment_code,
        "source_upload_id": frag.source_upload_id,
        "source_upload_checksum": frag.source_upload_checksum,
        "src_x": int(bundle.source_x_map[cy, cx]),
        "src_y": int(bundle.source_y_map[cy, cx]),
    }


def render_original_pixel_composite(
    placements: list[RenderFragmentInput],
    unplaced: list[RenderUnplacedInput],
    canvas: RenderCanvasSpec,
    loaded_assets: dict[str, tuple[bytes, bytes | None]],
    config: RenderConfig | None = None,
) -> RenderCompositeBundle:
    """Warp original fragment pixels using stored rigid transforms & masks, then validate."""
    t0 = time.perf_counter()
    cfg = config or RenderConfig()

    # Check duplicate fragment placements cleanly before deduplicating execution
    seen_ids: set[str] = set()
    duplicate_ids: list[str] = []
    deduped: list[RenderFragmentInput] = []
    for p in placements:
        if p.fragment_id in seen_ids:
            if p.fragment_id not in duplicate_ids:
                duplicate_ids.append(p.fragment_id)
            continue
        seen_ids.add(p.fragment_id)
        deduped.append(p)

    # Deterministic compositing authority order: locked first, then confidence desc, then fragment_code/id
    ordered = sorted(
        deduped,
        key=lambda p: (0 if p.is_locked else 1, -p.confidence, p.fragment_code, p.fragment_id),
    )

    span_w = max(1.0, float(canvas.max_x - canvas.min_x))
    span_h = max(1.0, float(canvas.max_y - canvas.min_y))
    max_span = max(span_w, span_h)
    render_scale = 1.0
    if max_span > cfg.max_render_dimension_px:
        render_scale = cfg.max_render_dimension_px / max_span

    canvas_w = max(1, int(math.ceil(span_w * render_scale)))
    canvas_h = max(1, int(math.ceil(span_h * render_scale)))

    # Output RGBA initialized transparent: missing paper gaps remain strictly (0, 0, 0, 0)
    canvas_rgba = np.zeros((canvas_h, canvas_w, 4), dtype=np.uint8)
    owner_index_map = np.full((canvas_h, canvas_w), -1, dtype=np.int32)
    source_x_map = np.full((canvas_h, canvas_w), -1, dtype=np.int32)
    source_y_map = np.full((canvas_h, canvas_w), -1, dtype=np.int32)
    hit_count = np.zeros((canvas_h, canvas_w), dtype=np.int32)

    interp_flag = cv2.INTER_LINEAR if cfg.interpolation == "bilinear" else cv2.INTER_NEAREST
    per_frag_masks: list[np.ndarray] = []
    provenance_records: list[FragmentProvenanceRecord] = []
    oob_fragment_ids: list[str] = []
    total_oob_pixels = 0

    # Composite in reverse authority so higher-priority fragments cleanly paint over lower-priority ones,
    # while tracking exact hit counts and pixel ownership for every visible pixel.
    authority_layers: list[tuple[int, RenderFragmentInput, np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray, int, int]] = []

    for idx, frag in enumerate(ordered):
        if frag.fragment_id not in loaded_assets:
            raise FileNotFoundError(f"Missing decoded image asset for fragment '{frag.fragment_id}'.")
        img_bytes, mask_bytes = loaded_assets[frag.fragment_id]
        bgra, bin_mask = _decode_png_rgba(img_bytes, mask_bytes)
        fh, fw = bgra.shape[:2]

        mat_2x3 = build_canvas_affine_2x3(
            frag.x,
            frag.y,
            frag.rotation,
            frag.scale,
            canvas.min_x,
            canvas.min_y,
            render_scale=render_scale,
        )

        # Warp source BGR and binary mask independently so non-paper pixels never bleed in
        warped_bgr = cv2.warpAffine(
            bgra[:, :, :3],
            mat_2x3,
            (canvas_w, canvas_h),
            flags=interp_flag,
            borderMode=cv2.BORDER_CONSTANT,
            borderValue=(0, 0, 0),
        )
        warped_mask = cv2.warpAffine(
            bin_mask,
            mat_2x3,
            (canvas_w, canvas_h),
            flags=cv2.INTER_NEAREST,
            borderMode=cv2.BORDER_CONSTANT,
            borderValue=0,
        )
        fg_bool = warped_mask > 127

        # Exact pixel coordinate provenance map (+1 offset so 0 cleanly indicates background/empty)
        xs_grid, ys_grid = np.meshgrid(np.arange(1, fw + 1, dtype=np.int32), np.arange(1, fh + 1, dtype=np.int32))
        warped_sx = cv2.warpAffine(
            xs_grid, mat_2x3, (canvas_w, canvas_h), flags=cv2.INTER_NEAREST, borderMode=cv2.BORDER_CONSTANT, borderValue=0
        )
        warped_sy = cv2.warpAffine(
            ys_grid, mat_2x3, (canvas_w, canvas_h), flags=cv2.INTER_NEAREST, borderMode=cv2.BORDER_CONSTANT, borderValue=0
        )

        # Keep only pixels whose coordinate lookup maps back inside valid source bounds
        fg_bool = fg_bool & (warped_sx > 0) & (warped_sy > 0)

        # Out-of-bounds pixel estimation by warping onto expanded box OR checking expected scaled area
        expected_fg = int(round(np.count_nonzero(bin_mask) * (frag.scale * render_scale) ** 2))
        actual_fg = int(np.count_nonzero(fg_bool))
        target_w_scaled = canvas.target_page_width * render_scale if canvas.target_page_width else None
        target_h_scaled = canvas.target_page_height * render_scale if canvas.target_page_height else None
        corner_oob = _compute_corner_oob_count(
            fw, fh, mat_2x3, canvas_w, canvas_h, target_w_scaled, target_h_scaled
        )
        oob_px = max(0, expected_fg - actual_fg) if corner_oob > 0 else 0
        if oob_px > 12 or corner_oob > 0:
            oob_fragment_ids.append(frag.fragment_id)
            total_oob_pixels += oob_px

        hit_count[fg_bool] += 1
        per_frag_masks.append(fg_bool)
        authority_layers.append((idx, frag, warped_bgr, fg_bool, warped_sx, warped_sy, mat_2x3, actual_fg, oob_px))

    # Paint from lowest authority to highest so winning fragments overwrite contested pixels deterministically
    for idx, frag, warped_bgr, fg_bool, warped_sx, warped_sy, mat_2x3, actual_fg, oob_px in reversed(authority_layers):
        # BGR -> RGB conversion for strict RGBA output PNG
        canvas_rgba[fg_bool, 0] = warped_bgr[fg_bool, 2]
        canvas_rgba[fg_bool, 1] = warped_bgr[fg_bool, 1]
        canvas_rgba[fg_bool, 2] = warped_bgr[fg_bool, 0]
        canvas_rgba[fg_bool, 3] = 255

        owner_index_map[fg_bool] = idx
        source_x_map[fg_bool] = warped_sx[fg_bool] - 1
        source_y_map[fg_bool] = warped_sy[fg_bool] - 1

    # Gather provenance stats per fragment after final winner allocation
    for idx, frag, _, fg_bool, _, _, mat_2x3, actual_fg, oob_px in authority_layers:
        composited_px = int(np.count_nonzero(owner_index_map == idx))
        overlapped_px = int(np.count_nonzero(fg_bool & (hit_count >= 2)))
        ys_v, xs_v = np.where(owner_index_map == idx)
        vb = [int(xs_v.min()), int(ys_v.min()), int(xs_v.max()) + 1, int(ys_v.max()) + 1] if len(xs_v) else [0, 0, 0, 0]
        provenance_records.append(
            FragmentProvenanceRecord(
                fragment_id=frag.fragment_id,
                fragment_code=frag.fragment_code,
                source_upload_id=frag.source_upload_id,
                source_upload_checksum=frag.source_upload_checksum,
                image_storage_key=frag.image_storage_key,
                mask_storage_key=frag.mask_storage_key,
                placed_x=round(frag.x, 3),
                placed_y=round(frag.y, 3),
                rotation=round(frag.rotation, 3),
                scale=round(frag.scale, 4),
                affine_matrix_2x3=[[round(float(v), 6) for v in row] for row in mat_2x3.tolist()],
                foreground_pixels=actual_fg,
                composited_pixels=composited_px,
                overlapped_pixels=overlapped_px,
                out_of_bounds_pixels=oob_px,
                visible_bbox=vb,
            )
        )

    # Pairwise pixel overlap conflicts
    overlap_conflicts: list[OverlapConflictItem] = []
    for i in range(len(ordered)):
        for j in range(i + 1, len(ordered)):
            inter = int(np.count_nonzero(per_frag_masks[i] & per_frag_masks[j]))
            if inter > 0:
                denom = max(1, min(int(np.count_nonzero(per_frag_masks[i])), int(np.count_nonzero(per_frag_masks[j]))))
                overlap_conflicts.append(
                    OverlapConflictItem(
                        fragment_a_id=ordered[i].fragment_id,
                        fragment_b_id=ordered[j].fragment_id,
                        fragment_a_code=ordered[i].fragment_code,
                        fragment_b_code=ordered[j].fragment_code,
                        overlap_pixels=inter,
                        overlap_ratio=round(inter / denom, 4),
                    )
                )

    total_visible = int(np.count_nonzero(canvas_rgba[:, :, 3] > 0))
    overlap_px_total = int(np.count_nonzero(hit_count >= 2))
    overlap_area_ratio = round(overlap_px_total / max(1, total_visible), 4)
    total_canvas_pixels = canvas_w * canvas_h
    missing_gap_pixels = total_canvas_pixels - total_visible
    missing_gap_ratio = round(missing_gap_pixels / max(1, total_canvas_pixels), 4)

    # Build diagnostics preview image on neutral slate checkerboard with overlap highlights
    preview_rgba = np.full((canvas_h, canvas_w, 4), (24, 30, 42, 255), dtype=np.uint8)
    # Copy composited pixels onto slate backdrop
    vis_mask = canvas_rgba[:, :, 3] > 0
    preview_rgba[vis_mask, :3] = canvas_rgba[vis_mask, :3]
    # Highlight overlapping contested pixels with crisp crimson tint
    ov_mask = hit_count >= 2
    if np.any(ov_mask):
        preview_rgba[ov_mask, 0] = np.clip(preview_rgba[ov_mask, 0].astype(np.int32) + 120, 0, 255).astype(np.uint8)
        preview_rgba[ov_mask, 1] = (preview_rgba[ov_mask, 1].astype(np.float32) * 0.45).astype(np.uint8)
        preview_rgba[ov_mask, 2] = (preview_rgba[ov_mask, 2].astype(np.float32) * 0.45).astype(np.uint8)

    # Draw subtle dashed boundary outline on each composited fragment for diagnostics inspection
    for rec in provenance_records:
        bx0, by0, bx1, by1 = rec.visible_bbox
        if bx1 > bx0 and by1 > by0:
            cv2.rectangle(preview_rgba, (bx0, by0), (bx1 - 1, by1 - 1), (56, 189, 248, 255), 1)

    orig_bytes = _encode_deterministic_png(canvas_rgba)
    prev_bytes = _encode_deterministic_png(preview_rgba)
    out_sha = hashlib.sha256(orig_bytes).hexdigest()
    prev_sha = hashlib.sha256(prev_bytes).hexdigest()

    seamless_bytes: bytes | None = None
    seamless_sha: str | None = None
    step_frames: list[tuple[str, str, str, bytes, dict[str, float]]] = []
    if cfg.seamless_mode:
        comp_buckets: dict[str, list[tuple[RenderFragmentInput, SeamLayer]]] = {}
        for _, frag, warped_bgr, fg_bool, _, _, _, _, _ in authority_layers:
            sl = SeamLayer(
                fragment_id=frag.fragment_id,
                warped_bgr=warped_bgr,
                fg_mask=fg_bool,
                is_locked=frag.is_locked,
            )
            comp_buckets.setdefault(frag.component_id or "C01", []).append((frag, sl))

        all_entries = [entry for entries in comp_buckets.values() for entry in entries]
        has_locked = any(f_item.is_locked for f_item, _ in all_entries)
        if cfg.stitch_components and len(all_entries) >= 2:
            if not has_locked:
                # Option B: start directly from individual raw pieces (eliminates wrong pre-glued solver blocks!)
                raw_items: list[tuple[str, list[SeamLayer], float | None]] = []
                for f_item, sl in all_entries:
                    orient_val = (
                        float(f_item.ocr_orientation_deg) + float(f_item.rotation)
                        if f_item.ocr_orientation_deg is not None
                        else None
                    )
                    lbl = f_item.fragment_code or f_item.fragment_id[:8]
                    raw_items.append((lbl, [sl], orient_val))

                seamless_rgba = stitch_multiseed_region_growing(
                    raw_items,
                    canvas_w,
                    canvas_h,
                    seam_refine_px=cfg.seam_refine_px,
                    equalize_exposure=cfg.equalize_exposure,
                    feather_radius_px=cfg.feather_radius_px,
                    bridge_micro_gaps_px=cfg.bridge_micro_gaps_px,
                    step_frames=step_frames,
                )
            elif len(comp_buckets) >= 2:
                # Preserve user-locked manual placements as rigid groups; stitch remaining clusters cleanly
                component_clusters: list[tuple[str, list[SeamLayer], float | None]] = []
                for cid, entries in comp_buckets.items():
                    angs: list[float] = []
                    for f_item, _ in entries:
                        if f_item.ocr_orientation_deg is not None:
                            angs.append(math.radians(float(f_item.ocr_orientation_deg) + float(f_item.rotation)))
                    orient_deg = (
                        math.degrees(
                            math.atan2(
                                sum(math.sin(a) for a in angs),
                                sum(math.cos(a) for a in angs),
                            )
                        )
                        if angs
                        else None
                    )
                    component_clusters.append((cid, [sl for _, sl in entries], orient_deg))

                seamless_rgba = stitch_component_composites(
                    component_clusters,
                    canvas_w,
                    canvas_h,
                    seam_refine_px=cfg.seam_refine_px,
                    equalize_exposure=cfg.equalize_exposure,
                    feather_radius_px=cfg.feather_radius_px,
                    bridge_micro_gaps_px=cfg.bridge_micro_gaps_px,
                    step_frames=step_frames,
                )
            else:
                seam_layers = [sl for _, sl in all_entries]
                seamless_rgba = build_seamless_rgba_composite(
                    seam_layers,
                    canvas_w,
                    canvas_h,
                    seam_refine_px=cfg.seam_refine_px,
                    equalize_exposure=cfg.equalize_exposure,
                    feather_radius_px=cfg.feather_radius_px,
                    bridge_micro_gaps_px=cfg.bridge_micro_gaps_px,
                )
        else:
            seam_layers = [sl for entries in comp_buckets.values() for _, sl in entries]
            seamless_rgba = build_seamless_rgba_composite(
                seam_layers,
                canvas_w,
                canvas_h,
                seam_refine_px=cfg.seam_refine_px,
                equalize_exposure=cfg.equalize_exposure,
                feather_radius_px=cfg.feather_radius_px,
                bridge_micro_gaps_px=cfg.bridge_micro_gaps_px,
            )
        if cfg.crop_to_content:
            seamless_rgba = crop_rgba_to_content(seamless_rgba, padding_px=24)
        if cfg.auto_upright:
            seamless_rgba = rotate_rgba_cardinal_upright(seamless_rgba)
        seamless_bytes = _encode_deterministic_png(seamless_rgba)
        seamless_sha = hashlib.sha256(seamless_bytes).hexdigest()
        from app.rendering.seamless import _encode_step_snapshot_png

        final_snap = _encode_step_snapshot_png(seamless_rgba)
        if final_snap:
            step_frames.append(
                (
                    "final_seamless",
                    "Final Upright Seamless Page",
                    "Exposure equalized, internal shadow bevels blended, micro-cracks healed, cropped, and rotated upright.",
                    final_snap,
                    {"canvas_w": float(seamless_rgba.shape[1]), "canvas_h": float(seamless_rgba.shape[0])},
                )
            )

    # Traceability proof across ALL visible pixels
    untraceable = int(np.count_nonzero(vis_mask & ((owner_index_map < 0) | (source_x_map < 0) | (source_y_map < 0))))
    traceable = total_visible - untraceable

    component_ids = {p.component_id for p in ordered}
    low_conf_ids = [p.fragment_id for p in ordered if p.confidence < cfg.low_confidence_threshold and not p.is_locked]

    checks = [
        ValidationCheckItem(
            check_name="duplicate_placements",
            passed=len(duplicate_ids) == 0,
            severity="error" if duplicate_ids else "info",
            count=len(duplicate_ids),
            details="No duplicate fragments placed." if not duplicate_ids else f"Duplicate fragment IDs: {duplicate_ids}",
        ),
        ValidationCheckItem(
            check_name="pixel_overlaps",
            passed=overlap_area_ratio <= cfg.overlap_error_ratio_threshold,
            severity="error" if overlap_area_ratio > cfg.overlap_error_ratio_threshold else ("warning" if overlap_px_total > 0 else "info"),
            count=overlap_px_total,
            details=f"{overlap_px_total} overlapping foreground pixels ({overlap_area_ratio:.2%}).",
        ),
        ValidationCheckItem(
            check_name="out_of_bounds",
            passed=len(oob_fragment_ids) == 0,
            severity="warning" if oob_fragment_ids else "info",
            count=len(oob_fragment_ids),
            details="All fragments fit inside canvas bounds." if not oob_fragment_ids else f"{len(oob_fragment_ids)} fragments exceed canvas bounds.",
        ),
        ValidationCheckItem(
            check_name="disconnected_and_unplaced",
            passed=(len(component_ids) <= 1 and len(unplaced) == 0),
            severity="warning" if (len(component_ids) > 1 or len(unplaced) > 0) else "info",
            count=len(unplaced) + max(0, len(component_ids) - 1),
            details=f"{len(component_ids)} component(s), {len(unplaced)} unplaced fragment(s).",
        ),
        ValidationCheckItem(
            check_name="pixel_provenance",
            passed=(untraceable == 0 and total_visible > 0),
            severity="error" if untraceable > 0 else "info",
            count=traceable,
            details=f"All {traceable} visible pixels trace strictly to original fragment cutouts; {missing_gap_pixels} transparent gap pixels preserved.",
        ),
    ]

    is_valid = (len(duplicate_ids) == 0) and (overlap_area_ratio <= cfg.overlap_error_ratio_threshold) and (untraceable == 0)

    validation = RenderValidationReport(
        is_valid=is_valid,
        has_duplicates=len(duplicate_ids) > 0,
        duplicate_fragment_ids=duplicate_ids,
        overlap_pixel_count=overlap_px_total,
        overlap_area_ratio=overlap_area_ratio,
        overlap_conflicts=overlap_conflicts,
        out_of_bounds_fragment_ids=oob_fragment_ids,
        out_of_bounds_pixel_count=total_oob_pixels,
        disconnected_component_count=len(component_ids),
        unplaced_fragment_count=len(unplaced),
        low_confidence_fragment_ids=low_conf_ids,
        visible_fragment_pixels=total_visible,
        missing_gap_pixels=missing_gap_pixels,
        missing_gap_ratio=missing_gap_ratio,
        checks=checks,
    )

    prov_summary = PixelProvenanceSummary(
        total_visible_pixels=total_visible,
        traceable_pixels=traceable,
        untraceable_pixels=untraceable,
        unique_source_uploads=sorted({p.source_upload_id for p in ordered}),
        unique_source_checksums=sorted({p.source_upload_checksum for p in ordered}),
        interpolation=cfg.interpolation,
    )

    elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    report = OriginalPixelRenderReport(
        renderer_version=RENDERER_VERSION,
        coordinate_convention=COORDINATE_CONVENTION,
        render_scale=round(render_scale, 6),
        canvas_width=canvas_w,
        canvas_height=canvas_h,
        output_sha256=out_sha,
        preview_sha256=prev_sha,
        seamless_sha256=seamless_sha,
        validation_report=validation,
        fragment_provenance=provenance_records,
        pixel_provenance_summary=prov_summary,
        processing_ms=elapsed_ms,
    )

    return RenderCompositeBundle(
        report=report,
        original_png_bytes=orig_bytes,
        preview_png_bytes=prev_bytes,
        owner_index_map=owner_index_map,
        source_x_map=source_x_map,
        source_y_map=source_y_map,
        ordered_fragments=ordered,
        seamless_png_bytes=seamless_bytes,
        assembly_step_frames=step_frames,
    )
