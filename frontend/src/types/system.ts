export interface DependencyHealth {
  name: string;
  status: 'healthy' | 'unhealthy' | string;
  durationMs: number;
  detail?: string | null;
}

export interface SystemStatusResponse {
  service: string;
  version: string;
  environment: string;
  status: 'healthy' | 'degraded' | string;
  correlationId: string;
  timestampUtc: string;
  dependencies: DependencyHealth[];
}

export interface ApiErrorEnvelope {
  errorCode: string;
  message: string;
  statusCode: number;
  correlationId: string;
  timestampUtc: string;
}
