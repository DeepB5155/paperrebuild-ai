import type { AuthResponse, UserDto } from '../types/auth';

const STORAGE_KEY = 'paperrebuild.auth.session';
type SessionListener = (session: AuthResponse | null) => void;
const listeners = new Set<SessionListener>();

export function getStoredSession(): AuthResponse | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    if (!raw) return null;
    return JSON.parse(raw) as AuthResponse;
  } catch {
    return null;
  }
}

export function setStoredSession(session: AuthResponse | null): void {
  if (session === null) {
    localStorage.removeItem(STORAGE_KEY);
  } else {
    localStorage.setItem(STORAGE_KEY, JSON.stringify(session));
  }
  listeners.forEach((listener) => listener(session));
}

export function updateStoredUser(user: UserDto): void {
  const current = getStoredSession();
  if (!current) return;
  setStoredSession({ ...current, user });
}

export function subscribeSession(listener: SessionListener): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}
