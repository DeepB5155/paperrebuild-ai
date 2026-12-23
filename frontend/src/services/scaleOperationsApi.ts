import { apiRequest } from './apiClient';
import type {
  LargeScalePageSolveResponse,
  Phase18StressReportDto,
} from '../types/scaleOperations';

export function fetchScaleStressBenchmark(scales = '200,500,1000'): Promise<Phase18StressReportDto> {
  return apiRequest<Phase18StressReportDto>(
    `/api/v1/system/scale-benchmark?scales=${encodeURIComponent(scales)}`,
  );
}

export function runLargeScaleReconstruction(
  projectId: string,
  pageId: string,
  options?: {
    enableHierarchical?: boolean;
    enableIncrementalReuse?: boolean;
    baseVersionId?: string | null;
    minScoreThreshold?: number;
  },
): Promise<LargeScalePageSolveResponse> {
  return apiRequest<LargeScalePageSolveResponse>(
    `/api/v1/projects/${projectId}/pages/${pageId}/reconstruct-large-scale`,
    {
      method: 'POST',
      body: JSON.stringify({
        enableHierarchical: options?.enableHierarchical ?? true,
        enableIncrementalReuse: options?.enableIncrementalReuse ?? false,
        baseVersionId: options?.baseVersionId ?? null,
        minScoreThreshold: options?.minScoreThreshold ?? 0.25,
      }),
    },
  );
}
