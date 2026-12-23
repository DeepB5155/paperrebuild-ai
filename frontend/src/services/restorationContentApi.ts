import { apiRequest } from './apiClient';
import type {
  ContentIntelligenceDto,
  OcrLanguageEvaluationReportDto,
  RestorationSettingsDto,
  RestoredVersionResponse,
} from '../types/restorationContent';

export function analyzePageContentIntelligence(
  projectId: string,
  pageId: string,
  scanDegradedRegions = true,
): Promise<ContentIntelligenceDto> {
  return apiRequest<ContentIntelligenceDto>(
    `/api/v1/projects/${projectId}/pages/${pageId}/content-intelligence`,
    {
      method: 'POST',
      body: JSON.stringify({ scanDegradedRegions }),
    },
  );
}

export function applyOptInRestorationDerivative(
  versionId: string,
  settings: RestorationSettingsDto,
  idempotencyKey?: string,
): Promise<RestoredVersionResponse> {
  return apiRequest<RestoredVersionResponse>(
    `/api/v1/reconstructions/${versionId}/restore-derivative`,
    {
      method: 'POST',
      body: JSON.stringify({ settings, idempotencyKey }),
    },
  );
}

export function fetchOcrLanguageEvaluation(): Promise<OcrLanguageEvaluationReportDto> {
  return apiRequest<OcrLanguageEvaluationReportDto>('/api/v1/system/ocr-language-evaluation');
}
