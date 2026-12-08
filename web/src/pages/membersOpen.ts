import { useCallback, useState } from "react";

/** Id del `aside`: el botón de miembros de la cabecera lo referencia en `aria-controls`. */
export const MEMBERS_DRAWER_ID = "members-drawer";

const STORAGE_KEY = "nexora.members.open";

/** Cerrado por defecto. Un almacenamiento bloqueado no debe romper la pantalla: el estado vale solo para esta sesión. */
function loadOpen(): boolean {
  try {
    return localStorage.getItem(STORAGE_KEY) === "1";
  } catch {
    return false;
  }
}

function saveOpen(open: boolean): void {
  try {
    localStorage.setItem(STORAGE_KEY, open ? "1" : "0");
  } catch {
    // Sin almacenamiento: no se recuerda entre sesiones.
  }
}

/** Si el cajón de miembros está abierto, recordado en `localStorage`. */
export function useMembersOpen(): [boolean, (open: boolean) => void] {
  const [open, setOpenState] = useState(loadOpen);
  const setOpen = useCallback((next: boolean) => {
    setOpenState(next);
    saveOpen(next);
  }, []);
  return [open, setOpen];
}
