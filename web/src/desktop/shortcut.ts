/** Captura y presentación del atajo de push-to-talk (formato `Ctrl+Alt+Space`, con códigos de `KeyboardEvent.code`). */

export interface ShortcutKeyEvent {
  code: string;
  ctrlKey: boolean;
  altKey: boolean;
  shiftKey: boolean;
  metaKey: boolean;
}

const MODIFIER_CODES = /^(Control|Shift|Alt|Meta|OS)(Left|Right)?$/;
const FUNCTION_KEY = /^F([1-9]|1\d|2[0-4])$/;

export type ShortcutCapture = { shortcut: string } | { error: string } | null;

/**
 * Convierte una pulsación en un atajo. `null` = aún solo hay modificadores (se sigue esperando la tecla).
 * Exige un modificador salvo en las teclas F1–F24: un atajo global de una tecla de texto la inutilizaría en todo el sistema.
 */
export function captureShortcut(event: ShortcutKeyEvent): ShortcutCapture {
  if (!event.code || event.code === "Unidentified" || MODIFIER_CODES.test(event.code)) return null;
  const mods = [event.ctrlKey && "Ctrl", event.altKey && "Alt", event.shiftKey && "Shift", event.metaKey && "Super"].filter(Boolean);
  if (mods.length === 0 && !FUNCTION_KEY.test(event.code)) {
    return { error: "Usa al menos un modificador (Ctrl, Alt, Mayús o Win), salvo con las teclas F1 a F24." };
  }
  return { shortcut: [...mods, event.code].join("+") };
}

const KEY_LABELS: Record<string, string> = {
  Space: "Espacio", Enter: "Intro", Backspace: "Retroceso", Tab: "Tab", ArrowUp: "↑", ArrowDown: "↓", ArrowLeft: "←", ArrowRight: "→",
  Backquote: "`", Minus: "-", Equal: "=", BracketLeft: "[", BracketRight: "]", Semicolon: ";", Quote: "'", Comma: ",", Period: ".",
  Slash: "/", Backslash: "\\", Delete: "Supr", Insert: "Insert", Home: "Inicio", End: "Fin", PageUp: "Re Pág", PageDown: "Av Pág",
};
const MOD_LABELS: Record<string, string> = { ctrl: "Ctrl", control: "Ctrl", alt: "Alt", shift: "Mayús", super: "Win", cmd: "Win", command: "Win" };

/** Texto para mostrar: `Ctrl+Alt+Space` -> `Ctrl + Alt + Espacio`. */
export function shortcutLabel(shortcut: string): string {
  return shortcut
    .split("+")
    .map((part) => {
      const mod = MOD_LABELS[part.toLowerCase()];
      if (mod) return mod;
      if (KEY_LABELS[part]) return KEY_LABELS[part];
      return part.replace(/^Key/, "").replace(/^Digit/, "").replace(/^Numpad/, "Num ");
    })
    .join(" + ");
}
