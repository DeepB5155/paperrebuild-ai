import { apiRequest } from './apiClient';

export interface V2CutPieceDto {
  index: number;
  width: number;
  height: number;
  sourceX: number;
  sourceY: number;
  areaPx: number;
  edgeType: string;
  qualityScore: number;
  isTouchingSplit: boolean;
  imagePngBase64: string;
}

export interface V2SegmentPiecesResponse {
  filename: string;
  sourceWidth: number;
  sourceHeight: number;
  backgroundType: string;
  pieceCount: number;
  overlayPngBase64: string;
  pieces: V2CutPieceDto[];
  processingMs: number;
}

export interface V2StraightenPieceResponse {
  width: number;
  height: number;
  angleAppliedDeg: number;
  confidence: number;
  method: string;
  reason: string;
  detectedText: string;
  ruledLineAngleDeg: number | null;
  dictWordHits: number;
  needsReview: boolean;
  imagePngBase64: string;
  processingMs: number;
}

export interface V2RotatePieceResponse {
  width: number;
  height: number;
  angleDeg: number;
  imagePngBase64: string;
}

export interface V2JoinPairRequest {
  pieceABase64: string;
  pieceBBase64: string;
  labelA?: string;
  labelB?: string;
  allowBFlip180?: boolean;
  allowFreeRotation?: boolean;
  equalizeExposure?: boolean;
  renderComposite?: boolean;
}

export interface V2JoinPairResponse {
  matched: boolean;
  score: number;
  confidence: number;
  angleAppliedDeg: number;
  bFlipped180: boolean;
  relDx: number;
  relDy: number;
  reason: string;
  metrics: Record<string, number>;
  width: number;
  height: number;
  mergedPngBase64: string | null;
  processingMs: number;
}

export function segmentV2Pieces(
  file: File,
  mode: 'combined' | 'individual' = 'combined',
  minArea = 120,
): Promise<V2SegmentPiecesResponse> {
  const form = new FormData();
  form.append('file', file);
  form.append('mode', mode);
  form.append('minArea', String(minArea));

  return apiRequest<V2SegmentPiecesResponse>('/api/v1/v2/segment-pieces', {
    method: 'POST',
    body: form,
  });
}

export function straightenV2Piece(
  imagePngBase64: string,
  filename: string,
  allowFineSkew = true,
): Promise<V2StraightenPieceResponse> {
  return apiRequest<V2StraightenPieceResponse>('/api/v1/v2/straighten-piece', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      imagePngBase64,
      filename,
      allowFineSkew,
    }),
  });
}

export function rotateV2Piece(
  imagePngBase64: string,
  angleDeg: number,
): Promise<V2RotatePieceResponse> {
  return apiRequest<V2RotatePieceResponse>('/api/v1/v2/rotate-piece', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      imagePngBase64,
      angleDeg,
    }),
  });
}

export function joinV2Pair(payload: V2JoinPairRequest): Promise<V2JoinPairResponse> {
  return apiRequest<V2JoinPairResponse>('/api/v1/v2/join-pair', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
  });
}
