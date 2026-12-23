import type { ReconstructionVersionDetailDto } from './reconstruction';

export interface ScaleBenchmarkRowDto {
  fragmentCount: number;
  matchingMs: number;
  solveMs: number;
  totalMs: number;
  peakMemoryMb: number;
  pairsConsidered: number;
  pairsFilteredOut: number;
  candidatesRetained: number;
  trueNeighborRecall: number;
  placedRatio: number;
  kabschRmsePx: number;
  throughputFragsPerSec: number;
}

export interface GpuAccelerationEvaluationDto {
  availableOnnxProviders: string[];
  cudaAvailable: boolean;
  cpuMatrixPrefilterMs1000: number;
  gpuRecommendedNow: boolean;
  engineeringDecision: string;
}

export interface Phase18StressReportDto {
  algorithmVersion: string;
  scalesTested: number[];
  results: ScaleBenchmarkRowDto[];
  gpuEvaluation: GpuAccelerationEvaluationDto;
  checkpointResumabilityVerified: boolean;
  incrementalReuseVerified: boolean;
  notes: string[];
  totalBenchmarkMs: number;
}

export interface HierarchicalStageReportDto {
  hierarchicalStagingUsed: boolean;
  stage1ClusterCount: number;
  stage2BridgesUsed: number;
  incrementalReuseUsed: boolean;
  reusedFragmentCount: number;
  recomputedFragmentCount: number;
  spatialIndexCellSizePx: number;
  solveMs: number;
}

export interface LargeScalePageSolveResponse {
  algorithmVersion: string;
  fragmentCount: number;
  pairsConsidered: number;
  pairsFilteredOut: number;
  candidatesRetained: number;
  matchingMs: number;
  peakMemoryMb: number;
  hierarchicalReport: HierarchicalStageReportDto;
  solvedVersion: ReconstructionVersionDetailDto;
}
