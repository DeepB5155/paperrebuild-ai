import type { AuthResponse } from '../types/auth';
import type { ApiErrorEnvelope } from '../types/system';
import { getStoredSession, setStoredSession } from './authStorage';

export const API_BASE_URL = (import.meta.env.VITE_API_BASE_URL as string | undefined)?.replace(/\/+$/, '') || 'http://localhost:5000';

export class ApiClientError extends Error {
  readonly statusCode: number;
  readonly errorCode?: string;
  readonly correlationId?: string;
  readonly errors?: Record<string, string[]>;

  constructor(
    message: string,
    statusCode: number,
    errorCode?: string,
    correlationId?: string,
    errors?: Record<string, string[]>,
  ) {
    super(message);
    this.name = 'ApiClientError';
    this.statusCode = statusCode;
    this.errorCode = errorCode;
    this.correlationId = correlationId;
    this.errors = errors;
  }
}

let inFlightRefresh: Promise<AuthResponse | null> | null = null;

async function refreshSession(): Promise<AuthResponse | null> {
  if (inFlightRefresh) {
    return inFlightRefresh;
  }

  const current = getStoredSession();
  if (!current?.refreshToken) {
    return null;
  }

  inFlightRefresh = (async () => {
    try {
      const response = await fetch(`${API_BASE_URL}/api/v1/auth/refresh`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Accept': 'application/json',
        },
        body: JSON.stringify({ refreshToken: current.refreshToken }),
      });

      if (!response.ok) {
        setStoredSession(null);
        return null;
      }

      const nextSession = (await response.json()) as AuthResponse;
      setStoredSession(nextSession);
      return nextSession;
    } catch {
      setStoredSession(null);
      return null;
    } finally {
      inFlightRefresh = null;
    }
  })();

  return inFlightRefresh;
}

export interface ApiRequestOptions extends RequestInit {
  skipAuth?: boolean;
}

export async function apiRequest<T>(path: string, init?: ApiRequestOptions): Promise<T> {
  const { skipAuth = false, ...fetchInit } = init ?? {};
  const correlationId = crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}`;
  const session = skipAuth ? null : getStoredSession();

  const headers = new Headers(fetchInit.headers);
  headers.set('Accept', 'application/json');
  headers.set('X-Correlation-ID', correlationId);
  if (session?.accessToken && !headers.has('Authorization')) {
    headers.set('Authorization', `Bearer ${session.accessToken}`);
  }

  let response = await fetch(`${API_BASE_URL}${path}`, {
    ...fetchInit,
    headers,
  });

  if (response.status === 401 && !skipAuth && session?.refreshToken) {
    const refreshed = await refreshSession();
    if (refreshed?.accessToken) {
      headers.set('Authorization', `Bearer ${refreshed.accessToken}`);
      response = await fetch(`${API_BASE_URL}${path}`, {
        ...fetchInit,
        headers,
      });
    }
  }

  if (!response.ok) {
    let envelope: (Partial<ApiErrorEnvelope> & { errors?: Record<string, string[]> }) | null = null;
    try {
      envelope = (await response.json()) as Partial<ApiErrorEnvelope> & { errors?: Record<string, string[]> };
    } catch {
      envelope = null;
    }

    throw new ApiClientError(
      envelope?.message || `API request failed with status ${response.status}`,
      response.status,
      envelope?.errorCode,
      envelope?.correlationId ?? response.headers.get('X-Correlation-ID') ?? correlationId,
      envelope?.errors,
    );
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

export function getApiBaseUrl(): string {
  return API_BASE_URL;
}
