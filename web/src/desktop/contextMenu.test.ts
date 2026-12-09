import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const flags = vi.hoisted(() => ({ desktop: true }));
vi.mock("./index", () => ({ isDesktop: () => flags.desktop }));

import { disableBrowserContextMenu } from "./contextMenu";

function rightClick(target: Element): boolean {
  const event = new MouseEvent("contextmenu", { bubbles: true, cancelable: true });
  target.dispatchEvent(event);
  return event.defaultPrevented;
}

describe("disableBrowserContextMenu", () => {
  let cleanup: () => void;

  beforeEach(() => {
    flags.desktop = true;
    document.body.innerHTML =
      '<p id="p">texto</p><input id="i" type="text"><input id="b" type="button"><textarea id="t"></textarea>' +
      '<div contenteditable="true"><span id="c">x</span></div>';
  });
  afterEach(() => {
    cleanup?.();
    window.getSelection()?.removeAllRanges();
  });

  it("en escritorio bloquea el menú en un elemento normal", () => {
    cleanup = disableBrowserContextMenu();
    expect(rightClick(document.getElementById("p")!)).toBe(true);
    expect(rightClick(document.getElementById("b")!)).toBe(true);
  });

  it("no lo bloquea en input de texto, textarea ni contenteditable", () => {
    cleanup = disableBrowserContextMenu();
    expect(rightClick(document.getElementById("i")!)).toBe(false);
    expect(rightClick(document.getElementById("t")!)).toBe(false);
    expect(rightClick(document.getElementById("c")!)).toBe(false);
  });

  it("no lo bloquea con texto seleccionado", () => {
    cleanup = disableBrowserContextMenu();
    const p = document.getElementById("p")!;
    const range = document.createRange();
    range.selectNodeContents(p);
    window.getSelection()!.addRange(range);
    expect(rightClick(p)).toBe(false);
  });

  it("no se duplica y la limpieza lo quita", () => {
    const add = vi.spyOn(document, "addEventListener");
    cleanup = disableBrowserContextMenu();
    disableBrowserContextMenu();
    expect(add.mock.calls.filter(([type]) => type === "contextmenu")).toHaveLength(1);
    add.mockRestore();
    cleanup();
    expect(rightClick(document.getElementById("p")!)).toBe(false);
  });

  it("fuera del escritorio no bloquea nada", () => {
    flags.desktop = false;
    cleanup = disableBrowserContextMenu();
    expect(rightClick(document.getElementById("p")!)).toBe(false);
  });
});
