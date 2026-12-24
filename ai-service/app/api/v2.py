"""Stateless V2 API endpoints for custom step-by-step reconstruction experiments."""

from __future__ import annotations

import base64
import io
import logging
from typing import Literal

import numpy as np
from fastapi import APIRouter, HTTPException, status
from PIL import Image
from pydantic import BaseModel, Field

from app.api.v2_orient import rotate_rgba_preserve_full, straighten_piece_rgba
from app.api.v2_pair import join_two_pieces_rgba
from app.segmentation import SegmentationConfig, segment_working_image

logger = logging.getLogger(__name__)
router = APIRouter(prefix="/api/v1/v2", tags=["V2"])


class V2SegmentPiecesRequest(BaseModel):
    """Base64 image payload for stateless piece detection and transparent cutout extraction."""

    image_base64: str = Field(..., min_length=16)
    filename: str = "upload.png"
    mode: Literal["combined", "individual"] = "combined"
    min_area: int = Field(default=120, ge=64, le=100_000)


class V2CutPieceDto(BaseModel):
    """Single cut transparent fragment ready for display in the V2 workspace."""

    index: int
    width: int
    height: int
    source_x: int
    source_y: int
    area_px: float
    edge_type: str
    quality_score: float
    is_touching_split: bool
    image_png_base64: str


class V2SegmentPiecesResponse(BaseModel):
    """Overlay preview plus all individual cut transparent PNG pieces."""

    filename: str
    source_width: int
    source_height: int
    background_type: str
    piece_count: int
    overlay_png_base64: str
    pieces: list[V2CutPieceDto]
    processing_ms: float


@router.post("/segment-pieces", response_model=V2SegmentPiecesResponse)
def segment_pieces_v2(request: V2SegmentPiecesRequest) -> V2SegmentPiecesResponse:
    """Detect fragments in an uploaded image and return individual transparent PNG cutouts."""
    raw_b64 = request.image_base64.strip()
    if "," in raw_b64 and raw_b64.lower().startswith("data:"):
        raw_b64 = raw_b64.split(",", 1)[1]

    try:
        image_bytes = base64.b64decode(raw_b64, validate=False)
    except Exception as exc:
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail="Invalid base64 image payload.",
        ) from exc

    if not image_bytes:
        raise HTTPException(status_code=status.HTTP_400_BAD_REQUEST, detail="Image payload is empty.")

    cfg = SegmentationConfig(
        upload_type=request.mode,
        segmentation_mode=request.mode,
        remove_background=True,
        detect_overlapping_pieces=True,
        minimum_fragment_area=request.min_area,
        padding_px=6,
    )

    try:
        output = segment_working_image(image_bytes, cfg)
    except ValueError as exc:
        raise HTTPException(status_code=status.HTTP_400_BAD_REQUEST, detail=str(exc)) from exc

    pieces: list[V2CutPieceDto] = []
    for frag in output.fragments:
        meta = frag.metadata
        pieces.append(
            V2CutPieceDto(
                index=meta.index,
                width=meta.crop_width,
                height=meta.crop_height,
                source_x=meta.bounding_box.x,
                source_y=meta.bounding_box.y,
                area_px=round(meta.area_px, 1),
                edge_type=meta.edge_type,
                quality_score=round(meta.quality_score, 3),
                is_touching_split=meta.is_touching_split,
                image_png_base64=base64.b64encode(frag.crop_rgba_png_bytes).decode("ascii"),
            )
        )

    logger.info(
        "V2 segment-pieces finished file=%s mode=%s pieces=%d ms=%.1f",
        request.filename,
        request.mode,
        len(pieces),
        output.processing_ms,
    )
    return V2SegmentPiecesResponse(
        filename=request.filename,
        source_width=output.working_width,
        source_height=output.working_height,
        background_type=output.background_type,
        piece_count=len(pieces),
        overlay_png_base64=base64.b64encode(output.overlay_png_bytes).decode("ascii"),
        pieces=pieces,
        processing_ms=round(output.processing_ms, 1),
    )


class V2StraightenPieceRequest(BaseModel):
    """Base64 RGBA PNG payload for stateless meaningful rotation/straightening."""

    image_png_base64: str = Field(..., min_length=16)
    filename: str = "piece.png"
    allow_fine_skew: bool = True


class V2StraightenPieceResponse(BaseModel):
    """Straightened transparent piece with angle, confidence, and human-readable reason."""

    width: int
    height: int
    angle_applied_deg: float
    confidence: float
    method: str
    reason: str
    detected_text: str
    ruled_line_angle_deg: float | None = None
    dict_word_hits: int
    needs_review: bool
    image_png_base64: str
    processing_ms: float


class V2RotatePieceRequest(BaseModel):
    """Manual exact rotation request (counter-clockwise degrees) for a single piece."""

    image_png_base64: str = Field(..., min_length=16)
    angle_deg: float = Field(..., ge=-360.0, le=360.0)


class V2RotatePieceResponse(BaseModel):
    """Manually rotated transparent piece PNG."""

    width: int
    height: int
    angle_deg: float
    image_png_base64: str


def _decode_rgba_base64(raw_b64: str) -> np.ndarray:
    cleaned = raw_b64.strip()
    if "," in cleaned and cleaned.lower().startswith("data:"):
        cleaned = cleaned.split(",", 1)[1]
    try:
        raw = base64.b64decode(cleaned, validate=False)
        img = Image.open(io.BytesIO(raw)).convert("RGBA")
        return np.array(img, dtype=np.uint8)
    except Exception as exc:
        raise HTTPException(
            status_code=status.HTTP_400_BAD_REQUEST,
            detail="Invalid base64 PNG piece image.",
        ) from exc


def _encode_rgba_base64(rgba: np.ndarray) -> str:
    buf = io.BytesIO()
    Image.fromarray(rgba, mode="RGBA").save(buf, format="PNG")
    return base64.b64encode(buf.getvalue()).decode("ascii")


@router.post("/straighten-piece", response_model=V2StraightenPieceResponse)
def straighten_piece_v2(request: V2StraightenPieceRequest) -> V2StraightenPieceResponse:
    """Automatically rotate and straighten one cut paper piece meaningfully."""
    rgba = _decode_rgba_base64(request.image_png_base64)
    res = straighten_piece_rgba(rgba, allow_fine_skew=request.allow_fine_skew)
    h, w = res.rotated_rgba.shape[:2]

    logger.info(
        "V2 straighten-piece file=%s angle=%.2f method=%s conf=%.2f hits=%d ms=%.1f",
        request.filename,
        res.angle_applied_deg,
        res.method,
        res.confidence,
        res.dict_word_hits,
        res.processing_ms,
    )
    return V2StraightenPieceResponse(
        width=w,
        height=h,
        angle_applied_deg=res.angle_applied_deg,
        confidence=res.confidence,
        method=res.method,
        reason=res.reason,
        detected_text=res.detected_text,
        ruled_line_angle_deg=res.ruled_line_angle_deg,
        dict_word_hits=res.dict_word_hits,
        needs_review=res.needs_review,
        image_png_base64=_encode_rgba_base64(res.rotated_rgba),
        processing_ms=res.processing_ms,
    )


@router.post("/rotate-piece", response_model=V2RotatePieceResponse)
def rotate_piece_v2(request: V2RotatePieceRequest) -> V2RotatePieceResponse:
    """Manually rotate one transparent piece cleanly without clipping."""
    rgba = _decode_rgba_base64(request.image_png_base64)
    rot = rotate_rgba_preserve_full(rgba, request.angle_deg, padding_px=6)
    h, w = rot.shape[:2]
    return V2RotatePieceResponse(
        width=w,
        height=h,
        angle_deg=request.angle_deg,
        image_png_base64=_encode_rgba_base64(rot),
    )


class V2JoinPairRequest(BaseModel):
    """Stateless request to align and optionally merge two transparent pieces into one joint."""

    piece_a_base64: str = Field(..., min_length=16)
    piece_b_base64: str = Field(..., min_length=16)
    label_a: str = "A"
    label_b: str = "B"
    allow_b_flip_180: bool = False
    allow_free_rotation: bool = False
    equalize_exposure: bool = True
    render_composite: bool = True


class V2JoinPairResponse(BaseModel):
    """Alignment score, human-readable seam proof, and optional merged composite PNG."""

    matched: bool
    score: float
    confidence: float
    angle_applied_deg: float
    b_flipped_180: bool
    rel_dx: int
    rel_dy: int
    reason: str
    metrics: dict[str, float]
    width: int = 0
    height: int = 0
    merged_png_base64: str | None = None
    processing_ms: float


@router.post("/join-pair", response_model=V2JoinPairResponse)
def join_pair_v2(request: V2JoinPairRequest) -> V2JoinPairResponse:
    """Find the strongest meaningful contour + line + ink joint between two pieces."""
    rgba_a = _decode_rgba_base64(request.piece_a_base64)
    rgba_b = _decode_rgba_base64(request.piece_b_base64)
    res = join_two_pieces_rgba(
        rgba_a,
        rgba_b,
        allow_b_flip_180=request.allow_b_flip_180,
        allow_free_rotation=request.allow_free_rotation,
        equalize_exposure=request.equalize_exposure,
        render_composite=request.render_composite,
    )

    merged_b64: str | None = None
    out_w, out_h = 0, 0
    if res.merged_rgba is not None:
        out_h, out_w = res.merged_rgba.shape[:2]
        merged_b64 = _encode_rgba_base64(res.merged_rgba)

    logger.info(
        "V2 join-pair %s+%s matched=%s score=%.1f conf=%.2f flip=%s ms=%.1f",
        request.label_a,
        request.label_b,
        res.matched,
        res.score,
        res.confidence,
        res.b_flipped_180,
        res.processing_ms,
    )
    return V2JoinPairResponse(
        matched=res.matched,
        score=res.score,
        confidence=res.confidence,
        angle_applied_deg=res.angle_applied_deg,
        b_flipped_180=res.b_flipped_180,
        rel_dx=res.rel_dx,
        rel_dy=res.rel_dy,
        reason=res.reason,
        metrics=res.metrics,
        width=out_w,
        height=out_h,
        merged_png_base64=merged_b64,
        processing_ms=res.processing_ms,
    )
