import { useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { Link, Navigate, useLocation, useNavigate, useParams } from "react-router-dom";
import { ApiError } from "../api/errors";
import { invitesApi } from "../api/client";
import type { Server } from "../api/types";
import { Alert } from "../components/Alert";
import { Field } from "../components/Field";
import { useAuth } from "../auth/AuthContext";
import { errorText } from "../hooks";

function AuthShell({ title, children }: { title: string; children: ReactNode }) {
  return (
    <main className="auth-page">
      <div className="auth-card">
        <h1>Nexora</h1>
        <h2>{title}</h2>
        {children}
      </div>
    </main>
  );
}

function Splash() {
  return <p className="splash" role="status">Cargando…</p>;
}

interface LocationState {
  from?: string;
}

export function LoginPage() {
  const { status, login } = useAuth();
  const navigate = useNavigate();
  const from = (useLocation().state as LocationState | null)?.from ?? "/";
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<Error | null>(null);
  const [busy, setBusy] = useState(false);

  if (status === "loading") return <Splash />;
  if (status === "authenticated") return <Navigate to={from} replace />;

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await login(email, password);
      void navigate(from, { replace: true });
    } catch (e) {
      setError(e instanceof Error ? e : new Error(String(e)));
      setBusy(false);
    }
  }

  const apiError = error instanceof ApiError ? error : null;
  return (
    <AuthShell title="Iniciar sesión">
      <form onSubmit={submit} noValidate>
        <Field label="Correo electrónico" type="email" autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} error={apiError?.field("email")} />
        <Field label="Contraseña" type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} error={apiError?.field("password")} />
        {error && !apiError?.hasFieldErrors && <Alert message={error.message} />}
        <button type="submit" disabled={busy}>Entrar</button>
      </form>
      <p className="auth-switch">
        ¿No tienes cuenta? <Link to="/register" state={{ from }}>Regístrate</Link>
      </p>
    </AuthShell>
  );
}

function RegisterForm({ initialCode, loginState }: { initialCode: string; loginState?: LocationState }) {
  const { register } = useAuth();
  const navigate = useNavigate();
  const [email, setEmail] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [password, setPassword] = useState("");
  const [inviteCode, setInviteCode] = useState(initialCode);
  const [error, setError] = useState<Error | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await register(email, displayName, password, inviteCode.trim());
      void navigate("/", { replace: true });
    } catch (e) {
      setError(e instanceof Error ? e : new Error(String(e)));
      setBusy(false);
    }
  }

  const apiError = error instanceof ApiError ? error : null;
  return (
    <AuthShell title="Crear cuenta">
      <form onSubmit={submit} noValidate>
        <Field label="Correo electrónico" type="email" autoComplete="email" value={email} onChange={(e) => setEmail(e.target.value)} error={apiError?.field("email")} />
        <Field label="Nombre visible" autoComplete="nickname" maxLength={32} value={displayName} onChange={(e) => setDisplayName(e.target.value)} error={apiError?.field("displayName")} />
        <Field label="Contraseña" type="password" autoComplete="new-password" hint="Mínimo 10 caracteres." value={password} onChange={(e) => setPassword(e.target.value)} error={apiError?.field("password")} />
        <Field label="Código de invitación (opcional)" autoComplete="off" value={inviteCode} onChange={(e) => setInviteCode(e.target.value)} error={apiError?.field("inviteCode")} />
        {error && !apiError?.hasFieldErrors && <Alert message={error.message} />}
        <button type="submit" disabled={busy}>Crear cuenta</button>
      </form>
      <p className="auth-switch">
        ¿Ya tienes cuenta? <Link to="/login" state={loginState}>Inicia sesión</Link>
      </p>
    </AuthShell>
  );
}

export function RegisterPage() {
  const { status } = useAuth();
  const from = (useLocation().state as LocationState | null)?.from;
  if (status === "loading") return <Splash />;
  if (status === "authenticated") return <Navigate to="/" replace />;
  return <RegisterForm initialCode="" {...(from ? { loginState: { from } } : {})} />;
}

/** La API responde 403 al aceptar una invitación solo cuando hay un veto vigente en ese servidor. */
const BANNED_INVITE_TEXT = "Te han vetado de este servidor: no puedes entrar con una invitación mientras dure el veto.";

/** Enlace de invitación: sin sesión, registro con el código relleno; con sesión, acepta y entra al servidor. */
export function InvitePage() {
  const { code = "" } = useParams();
  const { status } = useAuth();
  const navigate = useNavigate();
  const [error, setError] = useState<string | null>(null);
  const accepting = useRef<Promise<Server> | null>(null);

  useEffect(() => {
    if (status !== "authenticated") return;
    let active = true;
    // La misma promesa sirve al doble efecto de StrictMode: la invitación se acepta una sola vez.
    accepting.current ??= invitesApi.accept(code);
    accepting.current.then(
      (server) => active && void navigate(`/servers/${server.id}`, { replace: true }),
      (e: unknown) => active && setError(e instanceof ApiError && e.status === 403 ? BANNED_INVITE_TEXT : errorText(e)),
    );
    return () => {
      active = false;
    };
  }, [status, code, navigate]);

  if (status === "loading") return <Splash />;
  if (status === "anonymous") return <RegisterForm initialCode={code} loginState={{ from: `/invite/${encodeURIComponent(code)}` }} />;
  if (error) {
    return (
      <AuthShell title="Invitación">
        <Alert message={error} />
        <Link to="/">Volver al inicio</Link>
      </AuthShell>
    );
  }
  return <Splash />;
}
