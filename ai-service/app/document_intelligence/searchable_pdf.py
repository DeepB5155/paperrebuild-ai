"""Searchable PDF generator embedding original page image + invisible coordinate-aligned text layer."""

from __future__ import annotations

import hashlib
import io
import time
import zlib

from PIL import Image

from app.document_intelligence.models import PageOcrTextRegion


def _pdf_escape_text(text: str) -> bytes:
    """Encode string safely inside PDF literal parentheses for Standard Helvetica WinAnsi."""
    clean = "".join(ch if 32 <= ord(ch) <= 126 else " " for ch in text)
    clean = clean.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")
    return clean.encode("latin-1", errors="replace")


def build_searchable_pdf_bytes(
    pages: list[tuple[bytes, list[PageOcrTextRegion]]],
    dpi: int = 150,
) -> tuple[bytes, int]:
    """Generate a valid PDF 1.4 containing unmodified raster page images plus invisible `3 Tr` text.

    Each PDF page maps pixel coordinates `(page_x, page_y, page_height)` linearly to PDF points
    `(x * 72 / dpi, H_pt - (page_y + page_height * 0.8) * 72 / dpi)` so text selection and search
    align with the visual reconstructed pixels without drawing over them.
    """
    if not pages:
        raise ValueError("At least one page is required to build a searchable PDF.")

    pt_scale = 72.0 / max(72, dpi)
    objects: list[bytes] = []

    def add_obj(body: bytes) -> int:
        objects.append(body)
        return len(objects)  # 1-based PDF object number

    # Reserve object numbers:
    # 1 = Catalog, 2 = Pages, 3 = Font Helvetica (/F1)
    objects.append(b"")  # 1: placeholder
    objects.append(b"")  # 2: placeholder
    font_obj_id = add_obj(
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
    )

    page_obj_ids: list[int] = []
    total_regions = 0

    for img_bytes, regions in pages:
        with Image.open(io.BytesIO(img_bytes)) as im:
            rgba = im.convert("RGBA")
            w_px, h_px = rgba.size
            # Composite transparent background areas on white paper solely for PDF raster display
            rgb_sheet = Image.new("RGB", (w_px, h_px), (255, 255, 255))
            rgb_sheet.paste(rgba, mask=rgba.split()[3])
            raw_rgb = rgb_sheet.tobytes()

        compressed_rgb = zlib.compress(raw_rgb, level=6)
        w_pt = round(max(36.0, w_px * pt_scale), 2)
        h_pt = round(max(36.0, h_px * pt_scale), 2)

        img_dict = (
            f"<< /Type /XObject /Subtype /Image /Width {w_px} /Height {h_px} "
            f"/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {len(compressed_rgb)} >>"
        ).encode("ascii")
        img_obj_id = add_obj(img_dict + b"\nstream\n" + compressed_rgb + b"\nendstream")

        # Build content stream: draw original raster first, then invisible (`3 Tr`) text layer at exact coords
        stream_parts: list[bytes] = [
            f"q {w_pt} 0 0 {h_pt} 0 0 cm /Im0 Do Q\n".encode("ascii"),
            b"BT\n",
        ]
        for reg in regions:
            txt = (reg.display_text or "").strip()
            if not txt:
                continue
            total_regions += 1
            font_pt = max(6.0, min(48.0, reg.page_height * pt_scale * 0.78))
            pdf_x = round(max(0.0, reg.page_x * pt_scale), 2)
            # Flip top-left image Y into bottom-left PDF user space
            pdf_y = round(max(2.0, h_pt - (reg.page_y + reg.page_height * 0.82) * pt_scale), 2)
            escaped = _pdf_escape_text(txt)
            line_cmd = (
                f"/F1 {font_pt:.2f} Tf 3 Tr 1 0 0 1 {pdf_x:.2f} {pdf_y:.2f} Tm (".encode("ascii")
                + escaped
                + b") Tj\n"
            )
            stream_parts.append(line_cmd)
        stream_parts.append(b"ET\n")

        content_raw = b"".join(stream_parts)
        content_comp = zlib.compress(content_raw, level=6)
        content_obj_id = add_obj(
            f"<< /Filter /FlateDecode /Length {len(content_comp)} >>\nstream\n".encode("ascii")
            + content_comp
            + b"\nendstream"
        )

        page_body = (
            f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w_pt} {h_pt}] "
            f"/Resources << /Font << /F1 {font_obj_id} 0 R >> /XObject << /Im0 {img_obj_id} 0 R >> >> "
            f"/Contents {content_obj_id} 0 R >>"
        ).encode("ascii")
        page_obj_ids.append(add_obj(page_body))

    kids_str = " ".join(f"{pid} 0 R" for pid in page_obj_ids)
    objects[0] = b"<< /Type /Catalog /Pages 2 0 R >>"
    objects[1] = f"<< /Type /Pages /Kids [ {kids_str} ] /Count {len(page_obj_ids)} >>".encode("ascii")

    # Assemble binary PDF with accurate xref offsets
    out = bytearray(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
    offsets: list[int] = [0]
    for obj_num, body in enumerate(objects, start=1):
        offsets.append(len(out))
        out.extend(f"{obj_num} 0 obj\n".encode("ascii"))
        out.extend(body)
        out.extend(b"\nendobj\n")

    xref_pos = len(out)
    out.extend(f"xref\n0 {len(objects) + 1}\n".encode("ascii"))
    out.extend(b"0000000000 65535 f \n")
    for off in offsets[1:]:
        out.extend(f"{off:010d} 00000 n \n".encode("ascii"))
    out.extend(
        (
            f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\n"
            f"startxref\n{xref_pos}\n%%EOF\n"
        ).encode("ascii")
    )
    return bytes(out), total_regions


def compute_pdf_sha256(pdf_bytes: bytes) -> str:
    return hashlib.sha256(pdf_bytes).hexdigest()
