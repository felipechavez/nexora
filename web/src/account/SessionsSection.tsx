import { useState } from "react";
import { useAuth } from "../auth/AuthContext";
import { ConfirmDialog } from "../components/Dialogs";

/** Sesiones: cerrar todas, esta incluida. */
export function SessionsSection() {
  const { logoutAll } = useAuth();
  const [confirming, setConfirming] = useState(false);
  return (
    <section aria-labelledby="sessions-title">
      <h2 id="sessions-title">Sesiones</h2>
      <p>Cierra tu sesión en todos los dispositivos, también en este. Tendrás que volver a iniciar sesión.</p>
      <button type="button" className="danger" onClick={() => setConfirming(true)}>Cerrar todas las sesiones</button>
      {confirming && (
        <ConfirmDialog
          title="Cerrar todas las sesiones"
          message="Se cerrará la sesión en todos tus dispositivos, incluido este."
          confirmLabel="Cerrar todas las sesiones"
          onConfirm={logoutAll}
          onClose={() => setConfirming(false)}
        />
      )}
    </section>
  );
}
