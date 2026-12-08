import { useState, type FormEvent } from "react";
import { ApiError } from "../api/errors";
import type { ChannelType } from "../api/types";
import { errorText } from "../hooks";
import { Alert } from "./Alert";
import { Field } from "./Field";
import { Modal } from "./Modal";

interface ConfirmProps {
  title: string;
  message: string;
  confirmLabel: string;
  /** Texto del error cuando la API rechaza la acción (por defecto, el de la API). */
  describeError?: (error: unknown) => string;
  onConfirm: () => Promise<void>;
  onClose: () => void;
}

/** Confirmación de acciones destructivas. Si la API rechaza la acción, muestra el motivo. */
export function ConfirmDialog({ title, message, confirmLabel, describeError = errorText, onConfirm, onClose }: ConfirmProps) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function run() {
    setBusy(true);
    setError(null);
    try {
      await onConfirm();
      onClose();
    } catch (e) {
      setError(describeError(e));
      setBusy(false);
    }
  }

  return (
    <Modal title={title} onClose={onClose}>
      <p>{message}</p>
      <Alert message={error} />
      <div className="actions">
        <button type="button" className="secondary" onClick={onClose}>Cancelar</button>
        <button type="button" className="danger" onClick={run} disabled={busy}>{confirmLabel}</button>
      </div>
    </Modal>
  );
}

interface NameDialogProps {
  title: string;
  label: string;
  submitLabel: string;
  initialName?: string;
  /** Si se indica, muestra el selector de tipo de canal. */
  withType?: boolean;
  initialType?: ChannelType;
  /** Si se indica (solo Admin+, solo canales de voz), muestra la casilla del cifrado de extremo a extremo. */
  withE2ee?: { initial: boolean; warnOnChange?: boolean } | undefined;
  onSubmit: (name: string, type: ChannelType, e2ee: boolean) => Promise<void>;
  onClose: () => void;
}

/** Diálogo con un nombre (y opcionalmente el tipo de canal). Muestra los errores de validación por campo. */
export function NameDialog({ title, label, submitLabel, initialName = "", withType, initialType = "Text", withE2ee, onSubmit, onClose }: NameDialogProps) {
  const [name, setName] = useState(initialName);
  const [type, setType] = useState<ChannelType>(initialType);
  const [e2ee, setE2ee] = useState(withE2ee?.initial ?? false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | Error | null>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await onSubmit(name, type, type === "Voice" && e2ee);
      onClose();
    } catch (e) {
      setError(e instanceof Error ? e : new Error(String(e)));
      setBusy(false);
    }
  }

  const apiError = error instanceof ApiError ? error : null;
  return (
    <Modal title={title} onClose={onClose}>
      <form onSubmit={submit} noValidate>
        <Field label={label} value={name} onChange={(e) => setName(e.target.value)} error={apiError?.field("name")} maxLength={100} autoComplete="off" />
        {withType && (
          <div className="field">
            <label htmlFor="channel-type">Tipo</label>
            <select id="channel-type" value={type} onChange={(e) => setType(e.target.value as ChannelType)}>
              <option value="Text">Texto</option>
              <option value="Voice">Voz</option>
            </select>
            {apiError?.field("type") && <p className="field-error">{apiError.field("type")}</p>}
          </div>
        )}
        {withE2ee && type === "Voice" && (
          <div className="field field-check">
            <label htmlFor="channel-e2ee">
              <input id="channel-e2ee" type="checkbox" checked={e2ee} onChange={(e) => setE2ee(e.target.checked)} />{" "}
              Cifrado de extremo a extremo (los participantes necesitan una contraseña compartida)
            </label>
            <p className="hint">
              La contraseña se acuerda fuera de la aplicación; el servidor no la conoce ni puede recuperarla ni comprobar que se cifre.
            </p>
            {withE2ee.warnOnChange && e2ee !== withE2ee.initial && (
              <p className="hint" role="status">Al guardar, se desconectará a quienes estén ahora en el canal para que vuelvan a entrar con el modo nuevo.</p>
            )}
            {apiError?.field("e2ee") && <p className="field-error">{apiError.field("e2ee")}</p>}
          </div>
        )}
        {error && !apiError?.hasFieldErrors && <Alert message={error.message} />}
        <div className="actions">
          <button type="button" className="secondary" onClick={onClose}>Cancelar</button>
          <button type="submit" disabled={busy}>{submitLabel}</button>
        </div>
      </form>
    </Modal>
  );
}
