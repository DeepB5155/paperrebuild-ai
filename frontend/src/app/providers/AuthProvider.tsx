import { createContext, useContext, useEffect, useState, type PropsWithChildren } from 'react';
import {
  fetchCurrentUser,
  loginUser,
  logoutUser,
  registerUser,
  updateCurrentUser,
} from '../../services/authApi';
import {
  getStoredSession,
  setStoredSession,
  subscribeSession,
  updateStoredUser,
} from '../../services/authStorage';
import type {
  AuthResponse,
  LoginRequest,
  RegisterRequest,
  UpdateProfileRequest,
  UserDto,
} from '../../types/auth';

interface AuthContextValue {
  user: UserDto | null;
  isAuthenticated: boolean;
  isInitializing: boolean;
  login: (payload: LoginRequest) => Promise<void>;
  register: (payload: RegisterRequest) => Promise<void>;
  logout: () => Promise<void>;
  updateProfile: (payload: UpdateProfileRequest) => Promise<UserDto>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export function AuthProvider({ children }: PropsWithChildren) {
  const [session, setSession] = useState<AuthResponse | null>(() => getStoredSession());
  const [isInitializing, setIsInitializing] = useState<boolean>(() => Boolean(getStoredSession()));

  useEffect(() => {
    const unsubscribe = subscribeSession(setSession);
    return unsubscribe;
  }, []);

  useEffect(() => {
    let active = true;
    const initial = getStoredSession();
    if (!initial) {
      setIsInitializing(false);
      return;
    }

    fetchCurrentUser()
      .then((profile) => {
        if (active) {
          updateStoredUser(profile);
        }
      })
      .catch(() => {
        if (active) {
          setStoredSession(null);
        }
      })
      .finally(() => {
        if (active) {
          setIsInitializing(false);
        }
      });

    return () => {
      active = false;
    };
  }, []);

  async function login(payload: LoginRequest) {
    const next = await loginUser(payload);
    setStoredSession(next);
  }

  async function register(payload: RegisterRequest) {
    const next = await registerUser(payload);
    setStoredSession(next);
  }

  async function logout() {
    const current = getStoredSession();
    setStoredSession(null);
    if (current?.refreshToken) {
      try {
        await logoutUser(current.refreshToken);
      } catch {
        // Local session is already cleared even if backend revocation request fails.
      }
    }
  }

  async function updateProfile(payload: UpdateProfileRequest): Promise<UserDto> {
    const updated = await updateCurrentUser(payload);
    updateStoredUser(updated);
    return updated;
  }

  return (
    <AuthContext.Provider
      value={{
        user: session?.user ?? null,
        isAuthenticated: Boolean(session?.accessToken),
        isInitializing,
        login,
        register,
        logout,
        updateProfile,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
}

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used inside AuthProvider');
  }
  return ctx;
}
