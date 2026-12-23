export type CandidateMatchStatus = 'Proposed' | 'Accepted' | 'Rejected' | 'Reviewed';

export interface MatchingWeightsDto {
  geometry: number;
  edge: number;
  visual: number;
  ocr: number;
  color: number;
  isExperimental: boolean;
}

export interface RunMatchingRequest {
  topKPerFragment?: number;
  maxCandidatesTotal?: number;
  minEdgeLengthRatio?: number;
  minScoreThreshold?: number;
  allowRotation?: boolean;
  weights?: MatchingWeightsDto;
  idempotencyKey?: string;
}

export interface PairwiseTransformDto {
  edgeAIndex: number;
  edgeBIndex: number;
  relativeRotationDeg: number;
  translationXy: number[];
  scale: number;
  anchorAXy: number[];
  anchorBXy: number[];
  seamLengthPx: number;
  overlapPenaltyRatio: number;
}

export interface ScoreBreakdownDto {
  geometryScore: number | null;
  edgeScore: number | null;
  visualScore: number | null;
  ocrScore: number | null;
  colorScore: number | null;
  availableSignals: string[];
  unavailableSignals: string[];
  weightsUsed: Record<string, number>;
  weightsExperimentalNote: string;
  normalizedTotal: number;
  confidenceTier: 'high' | 'medium' | 'uncertain' | string;
  evidenceNotes: string[];
}

export interface CandidateMatchDto {
  id: string;
  jobId: string;
  fragmentAId: string;
  fragmentBId: string;
  fragmentACode: string;
  fragmentBCode: string;
  rankForA: number;
  edgeAClass: string;
  edgeBClass: string;
  score: number;
  status: CandidateMatchStatus;
  scoreBreakdown: ScoreBreakdownDto;
  transform: PairwiseTransformDto;
  createdAt: string;
  updatedAt: string;
}

export interface RunMatchingResponse {
  job: {
    id: string;
    pageId: string;
    jobType: string;
    status: string;
    progressPercent: number;
    algorithmVersion: string | null;
  };
  pairsConsidered: number;
  pairsFilteredOut: number;
  candidates: CandidateMatchDto[];
}
