import { isDesktop } from "./index";

const NON_TEXT_INPUTS = new Set(["button", "checkbox", "radio", "range", "color", "file", "image", "submit", "reset"]);

function isEditable(target: EventTarget | null): boolean {
  if (!(target instanceof Element)) return false;
  if (target.closest("textarea, [contenteditable]:not([contenteditable='false'])")) return true;
  const input = target.closest("input");
  return input !== null && !NON_TEXT_INPUTS.has(input.type);
}

function hasSelection(): boolean {
  return (window.getSelection()?.toString() ?? "") !== "";
}

/** Bloquea el menú contextual del navegador, salvo en campos de texto y con texto seleccionado. */
export function onContextMenu(event: MouseEvent): void {
  if (isEditable(event.target) || hasSelection()) return;
  event.preventDefault();
}

let installed: (() => void) | null = null;

/** Solo en escritorio. Idempotente: una segunda llamada no duplica el listener. Devuelve la función de limpieza. */
export function disableBrowserContextMenu(): () => void {
  if (!isDesktop()) return () => undefined;
  if (!installed) {
    document.addEventListener("contextmenu", onContextMenu);
    installed = () => {
      document.removeEventListener("contextmenu", onContextMenu);
      installed = null;
    };
  }
  return installed;
}
