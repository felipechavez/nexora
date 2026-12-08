import { describe, expect, it } from "vitest";
import { captureShortcut, shortcutLabel } from "./shortcut";

const key = (code: string, mods: Partial<Record<"ctrlKey" | "altKey" | "shiftKey" | "metaKey", boolean>> = {}) => ({
  code, ctrlKey: false, altKey: false, shiftKey: false, metaKey: false, ...mods,
});

describe("captureShortcut", () => {
  it("compone modificadores y tecla con KeyboardEvent.code", () => {
    expect(captureShortcut(key("Space", { ctrlKey: true, altKey: true }))).toEqual({ shortcut: "Ctrl+Alt+Space" });
    expect(captureShortcut(key("KeyP", { ctrlKey: true, shiftKey: true, metaKey: true }))).toEqual({ shortcut: "Ctrl+Shift+Super+KeyP" });
  });

  it("espera mientras solo hay modificadores", () => {
    for (const code of ["ControlLeft", "ShiftRight", "AltLeft", "MetaLeft", "OSLeft"]) expect(captureShortcut(key(code, { ctrlKey: true }))).toBeNull();
    expect(captureShortcut(key("Unidentified"))).toBeNull();
  });

  it("exige un modificador salvo en las teclas de función", () => {
    expect(captureShortcut(key("KeyA"))).toHaveProperty("error");
    expect(captureShortcut(key("Space"))).toHaveProperty("error");
    expect(captureShortcut(key("F9"))).toEqual({ shortcut: "F9" });
    expect(captureShortcut(key("F24"))).toEqual({ shortcut: "F24" });
    expect(captureShortcut(key("F25"))).toHaveProperty("error");
  });
});

describe("shortcutLabel", () => {
  it("muestra nombres legibles", () => {
    expect(shortcutLabel("Ctrl+Alt+Space")).toBe("Ctrl + Alt + Espacio");
    expect(shortcutLabel("Ctrl+Shift+KeyP")).toBe("Ctrl + Mayús + P");
    expect(shortcutLabel("Alt+Digit1")).toBe("Alt + 1");
    expect(shortcutLabel("F9")).toBe("F9");
  });
});
