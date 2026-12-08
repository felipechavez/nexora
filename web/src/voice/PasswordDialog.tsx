import { useState } from "react";
import { Field } from "../components/Field";
import { Modal } from "../components/Modal";
import { MIN_PASSWORD_LENGTH, passwordProblem } from "./e2ee";

/**
 * Pide la contraseña de un canal cifrado de extremo a extremo. Vive solo en el estado de este componente mientras está
 * abierto: al enviarla se entrega al controlador de voz (memoria) y se descarta. Nunca va a la API ni al almacenamiento.
 */
export function PasswordDialog({ channelName, changing, onSubmit, onClose }: {
  channelName: string;
  /** Reintroducir la contraseña en una sesión ya abierta (se vuelve a entrar al canal). */
  changing: boolean;
  onSubmit: (password: string) => void;
  onClose: () => void;
}) {
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);

  function submit() {
    const problem = passwordProblem(password);
    if (problem) {
      setError(problem);
      return;
    }
    onSubmit(password);
    // Se vacía antes de que el diálogo se desmonte: así el navegador no ve una contraseña escrita que se «envía».
    setPassword("");
  }

  return (
    <Modal title={`Contraseña de «${channelName}»`} onClose={onClose}>
      {/* Sin <form>: no hay envío nativo que dispare el aviso «¿Guardar contraseña?» del navegador. Enter envía desde el campo. */}
      <div>
        <p>
          {changing
            ? "Escribe de nuevo la contraseña del canal. Se volverá a entrar a la sala con ella."
            : "Este canal está cifrado de extremo a extremo. Escribe la contraseña que habéis acordado fuera de la aplicación."}
        </p>
        {/* `new-password` (Chrome no autorrellena ni ofrece guardar una credencial existente), sin `name` y con las marcas de los gestores. */}
        <Field
          label="Contraseña del canal"
          type="password"
          value={password}
          onChange={(e) => {
            setPassword(e.target.value);
            setError(null);
          }}
          error={error ?? undefined}
          hint={`Mínimo ${MIN_PASSWORD_LENGTH} caracteres. No se envía al servidor y no se puede recuperar: si la olvidas, tendréis que acordar otra.`}
          autoComplete="new-password"
          onKeyDown={(e) => {
            if (e.key === "Enter") {
              e.preventDefault();
              submit();
            }
          }}
          autoCorrect="off"
          autoCapitalize="off"
          spellCheck={false}
          data-1p-ignore="true"
          data-lpignore="true"
          data-bwignore="true"
          data-form-type="other"
        />
        <div className="actions">
          <button type="button" className="secondary" onClick={onClose}>Cancelar</button>
          <button type="button" onClick={submit}>{changing ? "Volver a entrar" : "Entrar"}</button>
        </div>
      </div>
    </Modal>
  );
}
