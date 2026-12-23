"""Deterministic synthetic dataset generator for Phase 14 accuracy and scale benchmarking."""

from __future__ import annotations

import hashlib
import io
import math
import random

import cv2
import numpy as np
from PIL import Image, ImageDraw

from app.evaluation.models import (
    ContentKind,
    CutPattern,
    DatasetFragmentTruth,
    DegradationKind,
    SyntheticDatasetSample,
)


def _grid_dims_for_count(target_count: int) -> tuple[int, int]:
    """Choose deterministic (rows, cols) grid matching exact requested fragment count."""
    best = (1, target_count)
    best_diff = target_count
    root = int(math.sqrt(target_count))
    for r in range(1, root + 2):
        if target_count % r == 0:
            c = target_count // r
            if abs(c - r) < best_diff:
                best_diff = abs(c - r)
                best = (r, c)
    return best


def _render_source_document(
    width: int,
    height: int,
    content_type: ContentKind,
    seed: int,
) -> np.ndarray:
    """Create a rich, high-contrast synthetic RGB paper sheet across 6 document content types."""
    rng = random.Random(seed)
    img = Image.new("RGB", (width, height), (244, 239, 226))
    draw = ImageDraw.Draw(img)

    # Subtle paper fiber texture
    arr = np.array(img, dtype=np.int16)
    noise_rng = np.random.default_rng(seed)
    grain = noise_rng.integers(-6, 7, size=(height, width, 1), dtype=np.int16)
    arr = np.clip(arr + grain, 0, 255).astype(np.uint8)
    img = Image.fromarray(arr, mode="RGB")
    draw = ImageDraw.Draw(img)

    margin = 24
    # Outer archival border + color header accent
    draw.rectangle([margin, margin, width - margin, height - margin], outline=(110, 96, 82), width=3)

    if content_type in ("printed", "mixed"):
        y = 40
        line_idx = 0
        while y < height - 45:
            color = (34, 42, 62) if line_idx % 5 == 0 else (28, 30, 34)
            line_h = 10 if line_idx % 5 == 0 else 6
            text_w = int((width - 90) * (0.72 + 0.25 * rng.random()))
            draw.rectangle([42, y, 42 + text_w, y + line_h], fill=color)
            # Small inter-word breaks for realistic OCR/text blobs
            for wx in range(60, 42 + text_w - 15, rng.randint(26, 48)):
                draw.rectangle([wx, y, wx + 5, y + line_h], fill=(244, 239, 226))
            y += 22 if line_idx % 5 == 0 else 16
            line_idx += 1

    if content_type in ("handwriting", "mixed"):
        step_y = 32 if content_type == "handwriting" else 64
        for y in range(65, height - 55, step_y):
            pts: list[tuple[int, int]] = []
            for x in range(48, width - 48, 12):
                dy = int(round(5.5 * math.sin((x + y) * 0.09 + rng.random() * 0.8)))
                pts.append((x, y + dy))
            if len(pts) >= 2:
                draw.line(pts, fill=(45, 58, 118), width=3)

    if content_type in ("table", "mixed"):
        x0, y0 = margin + 16, margin + 20
        x1, y1 = width - margin - 16, height - margin - 20
        cols = max(3, width // 140)
        rows = max(4, height // 80)
        for c in range(cols + 1):
            x = int(x0 + (x1 - x0) * c / cols)
            draw.line([(x, y0), (x, y1)], fill=(60, 72, 92), width=3)
        for r in range(rows + 1):
            y = int(y0 + (y1 - y0) * r / rows)
            draw.line([(x0, y), (x1, y)], fill=(60, 72, 92), width=3)

    if content_type in ("diagram", "mixed"):
        cx, cy = width // 2, height // 2
        radius = max(36, min(width, height) // 5)
        draw.ellipse([cx - radius, cy - radius, cx + radius, cy + radius], outline=(185, 54, 48), width=5)
        draw.line([(margin + 30, margin + 30), (width - margin - 30, height - margin - 30)], fill=(32, 128, 92), width=4)
        draw.line([(width - margin - 30, margin + 30), (margin + 30, height - margin - 30)], fill=(196, 124, 24), width=4)

    if content_type in ("image", "mixed"):
        # Smooth multi-tone photographic gradient band & geometric color blocks across cuts
        arr_rgb = np.array(img, dtype=np.float32)
        yy, xx = np.mgrid[0:height, 0:width]
        patch_mask = (xx > width * 0.2) & (xx < width * 0.85) & (yy > height * 0.2) & (yy < height * 0.8)
        arr_rgb[patch_mask, 0] = np.clip(arr_rgb[patch_mask, 0] * 0.4 + 135 * np.sin(xx[patch_mask] * 0.025) ** 2, 0, 255)
        arr_rgb[patch_mask, 1] = np.clip(arr_rgb[patch_mask, 1] * 0.45 + 125 * np.cos(yy[patch_mask] * 0.02) ** 2, 0, 255)
        arr_rgb[patch_mask, 2] = np.clip(arr_rgb[patch_mask, 2] * 0.55 + 90, 0, 255)
        img = Image.fromarray(arr_rgb.astype(np.uint8), mode="RGB")

    return np.array(img, dtype=np.uint8)


def _seam_curve(
    p0: tuple[float, float],
    p1: tuple[float, float],
    is_torn: bool,
    seed: int,
    steps: int = 16,
) -> list[tuple[float, float]]:
    """Build deterministic boundary polyline from p0 to p1 with unique torn wave profile if requested."""
    dx = p1[0] - p0[0]
    dy = p1[1] - p0[1]
    length = max(math.hypot(dx, dy), 1e-6)
    nx, ny = -dy / length, dx / length
    rng = random.Random(seed)
    freq1 = rng.uniform(2.0, 4.2)
    freq2 = rng.uniform(5.0, 8.5)
    phase = rng.uniform(0.0, math.tau)
    amp = min(8.0, length * 0.08) if is_torn else 0.0

    pts: list[tuple[float, float]] = []
    for i in range(steps + 1):
        t = i / steps
        # Zero amplitude cleanly at corners so adjacent seams meet without holes
        envelope = math.sin(math.pi * t)
        offset = amp * envelope * (0.65 * math.sin(freq1 * math.pi * t + phase) + 0.35 * math.cos(freq2 * math.pi * t))
        pts.append((p0[0] + dx * t + nx * offset, p0[1] + dy * t + ny * offset))
    return pts


def _rotate_crop_and_mask(
    rgba_crop: np.ndarray,
    angle_deg: float,
) -> tuple[np.ndarray, np.ndarray]:
    """Rotate RGBA fragment cleanly around center using transparent fill."""
    h, w = rgba_crop.shape[:2]
    if abs(angle_deg) < 1e-6:
        mask = np.where(rgba_crop[:, :, 3] >= 128, np.uint8(255), np.uint8(0))
        return rgba_crop, mask

    center = (w / 2.0, h / 2.0)
    mat = cv2.getRotationMatrix2D(center, -angle_deg, 1.0)
    cos_a = abs(mat[0, 0])
    sin_a = abs(mat[0, 1])
    new_w = max(w, int(math.ceil(h * sin_a + w * cos_a)))
    new_h = max(h, int(math.ceil(h * cos_a + w * sin_a)))
    mat[0, 2] += (new_w / 2.0) - center[0]
    mat[1, 2] += (new_h / 2.0) - center[1]

    rotated = cv2.warpAffine(
        rgba_crop,
        mat,
        (new_w, new_h),
        flags=cv2.INTER_LINEAR,
        borderMode=cv2.BORDER_CONSTANT,
        borderValue=(0, 0, 0, 0),
    )
    mask = np.where(rotated[:, :, 3] >= 128, np.uint8(255), np.uint8(0))
    return rotated, mask


def generate_synthetic_sample(
    *,
    fragment_count: int,
    cut_pattern: CutPattern = "mixed",
    content_type: ContentKind = "printed",
    degradation: DegradationKind = "clean",
    seed: int = 101,
    split_name: str = "validation",
) -> SyntheticDatasetSample:
    """Synthesize a deterministic document page sliced into N labeled fragments with ground truth."""
    rows, cols = _grid_dims_for_count(fragment_count)
    # Choose piece dimensions large enough to maintain valid feature extraction (>= 68px/fragment)
    tile_w = 110 if fragment_count <= 20 else 86
    tile_h = 110 if fragment_count <= 20 else 86
    page_w = cols * tile_w
    page_h = rows * tile_h

    src_rgb = _render_source_document(page_w, page_h, content_type, seed=seed)

    if degradation == "blurred":
        src_rgb = cv2.GaussianBlur(src_rgb, (5, 5), 1.3)
    elif degradation == "shadowed":
        yy, xx = np.mgrid[0:page_h, 0:page_w]
        grad = 0.52 + 0.48 * (1.0 - (xx / max(page_w, 1)) * 0.65 - (yy / max(page_h, 1)) * 0.25)
        src_rgb = np.clip(src_rgb.astype(np.float32) * grad[:, :, None], 0, 255).astype(np.uint8)

    src_buf = io.BytesIO()
    Image.fromarray(src_rgb, mode="RGB").save(src_buf, format="PNG")
    source_page_png = src_buf.getvalue()

    # Precompute shared internal horizontal and vertical cut polylines so adjacent borders complement cleanly
    h_seams: dict[tuple[int, int], list[tuple[float, float]]] = {}
    v_seams: dict[tuple[int, int], list[tuple[float, float]]] = {}

    for r in range(rows + 1):
        for c in range(cols):
            y = float(r * tile_h)
            x0, x1 = float(c * tile_w), float((c + 1) * tile_w)
            is_border = r == 0 or r == rows
            torn_edge = (not is_border) and (
                cut_pattern == "torn" or (cut_pattern == "mixed" and ((r + c) % 2 == 1))
            )
            h_seams[(r, c)] = _seam_curve((x0, y), (x1, y), torn_edge, seed=seed * 31 + r * 97 + c)

    for r in range(rows):
        for c in range(cols + 1):
            x = float(c * tile_w)
            y0, y1 = float(r * tile_h), float((r + 1) * tile_h)
            is_border = c == 0 or c == cols
            torn_edge = (not is_border) and (
                cut_pattern == "torn" or (cut_pattern == "mixed" and ((r + c) % 2 == 0))
            )
            v_seams[(r, c)] = _seam_curve((x, y0), (x, y1), torn_edge, seed=seed * 53 + r * 131 + c)

    rng = random.Random(seed + 777)
    drop_idx = (fragment_count // 2) if (degradation == "missing" and fragment_count >= 5) else -1

    fragments: list[DatasetFragmentTruth] = []
    id_by_rc: dict[tuple[int, int], str] = {}
    dropped_ids: list[str] = []

    idx = 0
    for r in range(rows):
        for c in range(cols):
            idx += 1
            frag_id = f"f-{split_name}-{seed}-{r}_{c}"
            frag_code = f"F{idx:03d}"

            # Stitch top (L->R), right (T->B), bottom (R->L), left (B->T)
            top = h_seams[(r, c)]
            right = v_seams[(r, c + 1)]
            bottom = list(reversed(h_seams[(r + 1, c)]))
            left = list(reversed(v_seams[(r, c)]))
            poly_pts = top[:-1] + right[:-1] + bottom[:-1] + left[:-1]

            xs = [p[0] for p in poly_pts]
            ys = [p[1] for p in poly_pts]
            min_x = max(0, int(math.floor(min(xs))) - 4)
            min_y = max(0, int(math.floor(min(ys))) - 4)
            max_x = min(page_w, int(math.ceil(max(xs))) + 4)
            max_y = min(page_h, int(math.ceil(max(ys))) + 4)

            cw = max(1, max_x - min_x)
            ch = max(1, max_y - min_y)

            local_poly = [[round(px - min_x, 2), round(py - min_y, 2)] for px, py in poly_pts]
            mask_arr = np.zeros((ch, cw), dtype=np.uint8)
            cv2.fillPoly(mask_arr, [np.round(np.array(local_poly)).astype(np.int32)], 255)

            sub_rgb = src_rgb[min_y:max_y, min_x:max_x]
            rgba = np.dstack([sub_rgb, mask_arr])

            rot_deg = 0.0
            if degradation == "rotated":
                rot_deg = rng.choice([-18.0, -9.0, 9.0, 15.0, 90.0])

            rot_rgba, rot_mask = _rotate_crop_and_mask(rgba, rot_deg)
            rh, rw = rot_mask.shape[:2]

            crop_buf = io.BytesIO()
            Image.fromarray(rot_rgba, mode="RGBA").save(crop_buf, format="PNG")
            mask_buf = io.BytesIO()
            Image.fromarray(rot_mask, mode="L").save(mask_buf, format="PNG")

            if (idx - 1) == drop_idx:
                dropped_ids.append(frag_id)
                continue

            id_by_rc[(r, c)] = frag_id
            fragments.append(
                DatasetFragmentTruth(
                    fragment_id=frag_id,
                    fragment_code=frag_code,
                    row=r,
                    col=c,
                    cut_pattern=cut_pattern,
                    true_x=float(min_x),
                    true_y=float(min_y),
                    true_rotation_deg=0.0,
                    applied_crop_rotation_deg=rot_deg,
                    width=rw,
                    height=rh,
                    local_polygon=local_poly,
                    source_polygon=[[round(px, 2), round(py, 2)] for px, py in poly_pts],
                    crop_rgba_png_bytes=crop_buf.getvalue(),
                    mask_png_bytes=mask_buf.getvalue(),
                )
            )

    # Build true adjacent edge pairs (4-neighbor grid adjacency for non-dropped pieces)
    gt_pairs: set[tuple[str, str]] = set()
    for (r, c), fa in id_by_rc.items():
        for dr, dc in ((0, 1), (1, 0)):
            fb = id_by_rc.get((r + dr, c + dc))
            if fb:
                pair = (fa, fb) if fa <= fb else (fb, fa)
                gt_pairs.add(pair)

    # Compose combined sheet scan placing fragments spaced apart (or slightly touching when overlapping)
    spacing = -8 if degradation == "overlapping" else 28
    cell_w = max(16, max(f.width for f in fragments) + spacing)
    cell_h = max(16, max(f.height for f in fragments) + spacing)
    margin_sheet = 36
    max_req_w = max(margin_sheet + f.col * cell_w + f.width for f in fragments) + margin_sheet
    max_req_h = max(margin_sheet + f.row * cell_h + f.height for f in fragments) + margin_sheet
    sheet_w = max(margin_sheet * 2 + cols * cell_w, max_req_w)
    sheet_h = max(margin_sheet * 2 + rows * cell_h, max_req_h)
    sheet_arr = np.full((sheet_h, sheet_w, 3), 16, dtype=np.uint8)

    if degradation == "shadowed":
        yy, xx = np.mgrid[0:sheet_h, 0:sheet_w]
        bg_shade = np.clip(14 + 28 * (xx / max(sheet_w, 1)), 8, 52).astype(np.uint8)
        sheet_arr[:, :, 0] = bg_shade
        sheet_arr[:, :, 1] = bg_shade
        sheet_arr[:, :, 2] = bg_shade + 4

    combined_boxes: list[tuple[int, int, int, int]] = []
    for f in fragments:
        px = margin_sheet + f.col * cell_w
        py = margin_sheet + f.row * cell_h
        with Image.open(io.BytesIO(f.crop_rgba_png_bytes)) as ci:
            crop_arr = np.array(ci, dtype=np.uint8)
        fg = crop_arr[:, :, 3] >= 128
        sub_dst = sheet_arr[py : py + f.height, px : px + f.width]
        sub_dst[fg] = crop_arr[:, :, :3][fg]
        combined_boxes.append((px, py, f.width, f.height))

    sheet_buf = io.BytesIO()
    Image.fromarray(sheet_arr, mode="RGB").save(sheet_buf, format="PNG")

    sample_id = hashlib.sha1(
        f"{split_name}:{fragment_count}:{cut_pattern}:{content_type}:{degradation}:{seed}".encode("utf-8")
    ).hexdigest()[:12]

    return SyntheticDatasetSample(
        sample_id=sample_id,
        name=f"{fragment_count}p_{cut_pattern}_{content_type}_{degradation}",
        cut_pattern=cut_pattern,
        content_type=content_type,
        degradation=degradation,
        fragment_count_target=fragment_count,
        rows=rows,
        cols=cols,
        page_width=page_w,
        page_height=page_h,
        source_page_png_bytes=source_page_png,
        combined_sheet_png_bytes=sheet_buf.getvalue(),
        fragments=fragments,
        combined_truth_boxes=combined_boxes,
        ground_truth_pairs=gt_pairs,
        dropped_fragment_ids=dropped_ids,
    )
