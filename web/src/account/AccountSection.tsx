import { useRef, useState, type FormEvent } from "react";
import { accountApi } from "../api/client";
import { ApiError } from "../api/errors";
import { useAuth } from "../auth/AuthContext";
import { Alert } from "../components/Alert";
import { Avatar } from "../components/Avatar";
import { Field } from "../components/Field";
import { errorText } from "../hooks";
import { AvatarImageError, prepareAvatar } from "./avatarImage";

const asApiError = (error: unknown) => (error instanceof ApiError ? error : null);

/** Mensaje general del error si no es de campo (los de campo salen en su `Field`). */
function generalError(error: unknown): string | null {
  const api = asApiError(error);
  return api?.hasFieldErrors ? null : error ? errorText(error) : null;
}

function AvatarBlock() {
  const { user, updateUser } = useAuth();
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const [pending, setPending] = useState<Blob | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function choose(file: File | undefined) {
    if (!file || !canvasRef.current) return;
    setError(null);
    setPending(null);
    try {
      setPending(await prepareAvatar(file, canvasRef.current));
    } catch (e) {
      setError(e instanceof AvatarImageError ? e.message : "No se pudo preparar la imagen.");
    }
  }

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError(null);
    try {
      await action();
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  const save = () => run(async () => {
    if (!pending) return;
    updateUser(await accountApi.uploadAvatar(pending));
    setPending(null);
  });
  const remove = () => run(async () => {
    updateUser(await accountApi.removeAvatar());
  });

  return (
    <div className="avatar-editor">
      <div className="avatar-preview">
        <canvas ref={canvasRef} width={256} height={256} hidden={!pending} role="img" aria-label="Vista previa del avatar" />
        {!pending && user && <Avatar className="avatar big" userId={user.id} avatarId={user.avatarId} name={user.displayName} />}
      </div>
      <div className="avatar-actions">
        <input
          ref={fileRef}
          type="file"
          accept="image/*"
          hidden
          aria-label="Archivo de avatar"
          onChange={(e) => {
            void choose(e.target.files?.[0]);
            e.target.value = "";
          }}
        />
        <button type="button" className="secondary" onClick={() => fileRef.current?.click()} disabled={busy}>Cambiar avatar</button>
        {pending && (
          <>
            <button type="button" onClick={() => void save()} disabled={busy}>Guardar avatar</button>
            <button type="button" className="secondary" onClick={() => setPending(null)} disabled={busy}>Descartar</button>
          </>
        )}
        {!pending && user?.avatarId && (
          <button type="button" className="secondary" onClick={() => void remove()} disabled={busy}>Quitar avatar</button>
        )}
        <p className="hint">PNG, JPEG o WebP. Se recorta en cuadrado a 256 px.</p>
        <Alert message={error} />
      </div>
    </div>
  );
}

function NameForm() {
  const { user, updateUser } = useAuth();
  const [name, setName] = useState(user?.displayName ?? "");
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      updateUser(await accountApi.updateProfile(name));
      setSaved(true);
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} noValidate>
      <Field label="Nombre visible" value={name} maxLength={32} autoComplete="nickname" onChange={(e) => setName(e.target.value)} error={asApiError(error)?.field("displayName")} />
      <Alert message={generalError(error)} />
      {saved && <p className="hint" role="status">Nombre actualizado.</p>}
      <button type="submit" disabled={busy}>Guardar nombre</button>
    </form>
  );
}

function EmailForm() {
  const { user, updateUser } = useAuth();
  const [email, setEmail] = useState(user?.email ?? "");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      updateUser(await accountApi.changeEmail(email, password));
      setPassword("");
      setSaved(true);
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  }

  const api = asApiError(error);
  return (
    <form onSubmit={submit} noValidate>
      <Field label="Correo electrónico" type="email" value={email} maxLength={256} autoComplete="email" onChange={(e) => setEmail(e.target.value)} error={api?.field("email")} />
      <Field label="Confirma con tu contraseña" type="password" value={password} autoComplete="current-password" onChange={(e) => setPassword(e.target.value)} error={api?.field("currentPassword")} />
      <Alert message={generalError(error)} />
      {saved && <p className="hint" role="status">Correo actualizado.</p>}
      <button type="submit" disabled={busy}>Guardar correo</button>
    </form>
  );
}

function PasswordForm() {
  const { updateUser } = useAuth();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState<unknown>(null);
  const [mismatch, setMismatch] = useState<string | undefined>();
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setSaved(false);
    if (next !== confirm) {
      setMismatch("Las contraseñas no coinciden.");
      return;
    }
    setMismatch(undefined);
    setBusy(true);
    try {
      // La API devuelve un access token nuevo (el stamp cambió) y `changePassword` lo guarda: la sesión sigue activa.
      updateUser((await accountApi.changePassword(current, next)).user);
      setCurrent("");
      setNext("");
      setConfirm("");
      setSaved(true);
    } catch (e) {
      setError(e);
    } finally {
      setBusy(false);
    }
  }

  const api = asApiError(error);
  return (
    <form onSubmit={submit} noValidate>
      <Field label="Contraseña actual" type="password" value={current} autoComplete="current-password" onChange={(e) => setCurrent(e.target.value)} error={api?.field("currentPassword")} />
      <Field label="Contraseña nueva" type="password" value={next} autoComplete="new-password" hint="Mínimo 10 caracteres." onChange={(e) => setNext(e.target.value)} error={api?.field("newPassword")} />
      <Field label="Repite la contraseña nueva" type="password" value={confirm} autoComplete="new-password" onChange={(e) => setConfirm(e.target.value)} error={mismatch} />
      <Alert message={generalError(error)} />
      {saved && <p className="hint" role="status">Contraseña cambiada. Se han cerrado tus otras sesiones.</p>}
      <button type="submit" disabled={busy}>Cambiar contraseña</button>
    </form>
  );
}

/** Mi cuenta: avatar, nombre visible, correo y contraseña. */
export function AccountSection() {
  return (
    <section aria-labelledby="account-title">
      <h2 id="account-title">Mi cuenta</h2>
      <AvatarBlock />
      <NameForm />
      <EmailForm />
      <PasswordForm />
    </section>
  );
}
