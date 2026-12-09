import { useState, type FormEvent } from "react";
import { Link } from "react-router-dom";
import { ApiError } from "../api/errors";
import { useAuth } from "../auth/AuthContext";
import { Alert } from "../components/Alert";
import { Field } from "../components/Field";
import { errorText } from "../hooks";
import { useServers } from "../pages/ServersContext";

export const DELETE_CONFIRMATION = "ELIMINAR";

interface OwnedServer {
  id: string;
  name: string;
}

function OwnedList({ servers }: { servers: OwnedServer[] }) {
  return (
    <>
      <p id="owned-servers-reason">
        Eres propietario de estos servidores. Bórralos desde sus ajustes antes de eliminar tu cuenta:
      </p>
      <ul className="owned-servers" aria-describedby="owned-servers-reason">
        {servers.map((s) => <li key={s.id}><Link className="link" to={`/servers/${s.id}/settings`}>{s.name}</Link></li>)}
      </ul>
    </>
  );
}

/** Zona de peligro: borrar la cuenta. Bloqueada mientras el usuario sea Owner de algún servidor. */
export function DangerZoneSection() {
  const { deleteAccount } = useAuth();
  const { servers, refresh } = useServers();
  const [password, setPassword] = useState("");
  const [confirmation, setConfirmation] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>(null);
  // La API rechazó el borrado por servidores propios: sigue bloqueado hasta recargar, aunque la lista aún no los refleje.
  const [conflict, setConflict] = useState(false);

  // La lista sale en vivo de useServers(): tras un 409 se recarga y se actualiza sola.
  const owned: OwnedServer[] = servers.filter((s) => s.role === "Owner").map(({ id, name }) => ({ id, name }));
  const blocked = owned.length > 0 || conflict;
  const canDelete = !blocked && password.length > 0 && confirmation === DELETE_CONFIRMATION && !busy;

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (!canDelete) return;
    setBusy(true);
    setError(null);
    try {
      await deleteAccount(password, confirmation);
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        // Cambió su rol desde otro dispositivo: se recarga la lista de servidores y se bloquea el borrado.
        setConflict(true);
        refresh();
      } else {
        setError(e);
      }
      setBusy(false);
    }
  }

  const api = error instanceof ApiError ? error : null;
  return (
    <section aria-labelledby="danger-title" className="danger-zone">
      <h2 id="danger-title">Zona de peligro</h2>
      <p>
        Eliminar tu cuenta es permanente: se cierran tus sesiones, sales de todos los servidores y tu correo queda libre.
        Tus mensajes se conservan con el autor «Usuario eliminado».
      </p>
      {owned.length > 0 && <OwnedList servers={owned} />}
      {conflict && owned.length === 0 && (
        <p id="conflict-reason" className="alert" role="alert">No se puede borrar la cuenta mientras seas propietario de algún servidor. Recarga la página para ver tus servidores.</p>
      )}
      <form onSubmit={submit} noValidate aria-label="Eliminar cuenta">
        {!blocked && (
          <>
            <Field label="Contraseña" type="password" value={password} autoComplete="current-password"
              onChange={(e) => setPassword(e.target.value)} error={api?.field("password")} />
            <Field label={`Escribe ${DELETE_CONFIRMATION} para confirmar`} value={confirmation} autoComplete="off"
              onChange={(e) => setConfirmation(e.target.value)} error={api?.field("confirmation")} />
          </>
        )}
        {error !== null && !api?.hasFieldErrors && <Alert message={errorText(error)} />}
        <button type="submit" className="danger" disabled={!canDelete} aria-describedby={owned.length > 0 ? "owned-servers-reason" : conflict ? "conflict-reason" : undefined}>
          Eliminar mi cuenta
        </button>
      </form>
    </section>
  );
}
