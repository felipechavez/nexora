import { describe, expect, it } from "vitest";
import { applyLatestPage, applyOlderPage, emptyList, findSentCopy, listReducer, markDeleted, renameAuthor, updateMessage, upsertMessage } from "./messages";
import { id, msg } from "./testData";

const ids = (l: { items: { id: string }[] }) => l.items.map((m) => m.id);

describe("lista de mensajes", () => {
  it("deduplica la respuesta del POST y el evento MessageCreated, en cualquier orden", () => {
    const a = upsertMessage(upsertMessage(emptyList, msg(1)), msg(1));
    expect(a.items).toHaveLength(1);
    const b = listReducer(listReducer(emptyList, { type: "created", message: msg(2) }), { type: "created", message: msg(2) });
    expect(b.items).toHaveLength(1);
  });

  it("la paginación (del más nuevo al más antiguo) conserva el orden ascendente", () => {
    const first = applyLatestPage(emptyList, { items: [msg(5), msg(4), msg(3)], hasMore: true });
    expect(ids(first)).toEqual([id(3), id(4), id(5)]);
    const older = applyOlderPage(first, { items: [msg(2), msg(1)], hasMore: false });
    expect(ids(older)).toEqual([id(1), id(2), id(3), id(4), id(5)]);
    expect(older.hasMore).toBe(false);
  });

  it("un evento que llega antes de la primera página no se duplica al cargarla", () => {
    const withEvent = upsertMessage(emptyList, msg(5));
    const loaded = applyLatestPage(withEvent, { items: [msg(5), msg(4)], hasMore: false });
    expect(ids(loaded)).toEqual([id(4), id(5)]);
  });

  it("al recargar tras reconectar fusiona y aplica ediciones; con hueco, manda la página", () => {
    const current = { items: [msg(1), msg(2), msg(3)], hasMore: true };
    const merged = applyLatestPage(current, { items: [msg(4), msg(3, { content: "editado" })], hasMore: true });
    expect(ids(merged)).toEqual([id(1), id(2), id(3), id(4)]);
    expect(merged.items[2]!.content).toBe("editado");
    expect(merged.hasMore).toBe(true);

    const gap = applyLatestPage(current, { items: [msg(9), msg(8)], hasMore: true });
    expect(ids(gap)).toEqual([id(8), id(9)]);
  });

  it("editar solo afecta a mensajes cargados; borrar deja un marcador", () => {
    const list = { items: [msg(1, { mentions: ["u1"] })], hasMore: false };
    expect(updateMessage(list, msg(7))).toBe(list);
    expect(updateMessage(list, msg(1, { content: "nuevo", editedAt: "2026-01-01T11:00:00Z" })).items[0]!.content).toBe("nuevo");
    const deleted = markDeleted(list, id(1)).items[0]!;
    expect(deleted).toMatchObject({ deleted: true, content: "", mentions: [], attachments: [] });
  });

  it("findSentCopy detecta un envío que sí llegó (por id, sin depender del reloj) para no duplicarlo al reintentar", () => {
    const mine = msg(5, { author: { id: "me", displayName: "Yo" }, content: "hola", createdAt: "2020-01-01T00:00:00Z" });
    expect(findSentCopy([mine], "me", "  hola ", id(4))).toBe(mine);
    expect(findSentCopy([mine], "me", "hola", null)).toBe(mine);
    expect(findSentCopy([mine], "me", "otro", id(4))).toBeUndefined();
    expect(findSentCopy([mine], "otro", "hola", id(4))).toBeUndefined();
    // Un mensaje igual pero anterior al último conocido es otro envío, no este.
    expect(findSentCopy([mine], "me", "hola", id(5))).toBeUndefined();
    expect(findSentCopy([{ ...mine, deleted: true }], "me", "hola", id(4))).toBeUndefined();
  });
});

describe("renameAuthor", () => {
  const list = { items: [msg(1), msg(2, { author: { id: "u3", displayName: "Marta" } }), msg(3)], hasMore: false };

  it("cambia el nombre de autor en todos los mensajes del usuario y no toca los demás", () => {
    const next = listReducer(list, { type: "renamed", userId: "u2", displayName: "Luis Nuevo" });
    expect(next.items.map((m) => m.author.displayName)).toEqual(["Luis Nuevo", "Marta", "Luis Nuevo"]);
    expect(next.items[0]?.author.id).toBe("u2");
    expect(next.items[1]).toBe(list.items[1]);
  });

  it("sin mensajes del usuario o con el mismo nombre devuelve la misma lista", () => {
    expect(renameAuthor(list, "u9", "Otro")).toBe(list);
    expect(renameAuthor(list, "u2", "Luis")).toBe(list);
  });
});
