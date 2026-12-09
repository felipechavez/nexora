import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { accountApi, authApi } from "../api/client";
import { onSessionLost, restoreSession } from "../api/session";
import type { User } from "../api/types";
import { clearAvatarCache } from "../profile/avatarCache";

type Status = "loading" | "anonymous" | "authenticated";

interface AuthValue {
  status: Status;
  user: User | null;
  login: (email: string, password: string) => Promise<void>;
  register: (email: string, displayName: string, password: string, inviteCode?: string) => Promise<void>;
  logout: () => Promise<void>;
  /** Fusiona parcialmente el usuario (nombre, avatar y, si viene, el correo): lo que no se indica se conserva. */
  updateUser: (changes: UserChanges) => void;
  /** Cierra todas las sesiones (la actual incluida) y limpia la sesión local. Si falla, la sesión se mantiene. */
  logoutAll: () => Promise<void>;
  /** Borra la cuenta y limpia la sesión local. Si la API lo rechaza (contraseña, servidores propios), la sesión se mantiene. */
  deleteAccount: (password: string, confirmation: string) => Promise<void>;
}

export type UserChanges = Partial<Pick<User, "displayName" | "avatarId" | "email">>;

const AuthContext = createContext<AuthValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<{ status: Status; user: User | null }>({ status: "loading", user: null });

  useEffect(() => {
    let active = true;
    // El refresh es single-flight: el doble efecto de StrictMode comparte la misma petición.
    void restoreSession().then((user) => {
      if (active) setState(user ? { status: "authenticated", user } : { status: "anonymous", user: null });
    });
    const unsubscribe = onSessionLost(() => setState({ status: "anonymous", user: null }));
    return () => {
      active = false;
      unsubscribe();
    };
  }, []);

  // Al cerrar o perder la sesión (logout, logoutAll, deleteAccount, sesión perdida) no se conservan URLs ni fallos del avatar.
  useEffect(() => {
    if (state.status === "anonymous") clearAvatarCache();
  }, [state.status]);

  const login = useCallback(async (email: string, password: string) => {
    const auth = await authApi.login(email, password);
    setState({ status: "authenticated", user: auth.user });
  }, []);

  const register = useCallback(async (email: string, displayName: string, password: string, inviteCode?: string) => {
    const auth = await authApi.register(email, displayName, password, inviteCode);
    setState({ status: "authenticated", user: auth.user });
  }, []);

  const logout = useCallback(async () => {
    // Si el cierre falla (red o 5xx) la sesión se mantiene y el error llega a quien llama.
    await authApi.logout();
    setState({ status: "anonymous", user: null });
  }, []);

  const updateUser = useCallback((changes: UserChanges) => {
    setState((current) => (current.user ? { ...current, user: { ...current.user, ...changes } } : current));
  }, []);

  const logoutAll = useCallback(async () => {
    await accountApi.logoutAll();
    setState({ status: "anonymous", user: null });
  }, []);

  const deleteAccount = useCallback(async (password: string, confirmation: string) => {
    await accountApi.deleteAccount(password, confirmation);
    setState({ status: "anonymous", user: null });
  }, []);

  const value = useMemo<AuthValue>(
    () => ({ ...state, login, register, logout, updateUser, logoutAll, deleteAccount }),
    [state, login, register, logout, updateUser, logoutAll, deleteAccount],
  );
  return <AuthContext value={value}>{children}</AuthContext>;
}

// eslint-disable-next-line react-refresh/only-export-components
export function useAuth(): AuthValue {
  const value = useContext(AuthContext);
  if (!value) throw new Error("useAuth debe usarse dentro de AuthProvider.");
  return value;
}
