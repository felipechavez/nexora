import { describe, expect, it, vi } from "vitest";
import { ChannelNames, messageNotification, wantsNotification } from "./notify";

const base = { authorName: "Ana", channelName: "general" };

describe("messageNotification", () => {
  it("las menciones notifican por defecto, sin el texto del mensaje", () => {
    expect(messageNotification({ notifyMentions: true, notifyAll: false }, { ...base, mentioned: true })).toEqual({
      title: "Nexora", body: "Ana te ha mencionado en #general",
    });
  });

  it("un mensaje sin mención no notifica salvo que se pida cualquier mensaje", () => {
    expect(messageNotification({ notifyMentions: true, notifyAll: false }, { ...base, mentioned: false })).toBeNull();
    expect(messageNotification({ notifyMentions: true, notifyAll: true }, { ...base, mentioned: false })?.body).toBe("Ana ha escrito en #general");
  });

  it("con las menciones desactivadas, una mención solo notifica si se piden todos los mensajes", () => {
    expect(messageNotification({ notifyMentions: false, notifyAll: false }, { ...base, mentioned: true })).toBeNull();
    expect(messageNotification({ notifyMentions: false, notifyAll: true }, { ...base, mentioned: true })).not.toBeNull();
  });

  it("sin nombre de canal el texto sale igualmente", () => {
    expect(messageNotification({ notifyMentions: true, notifyAll: false }, { authorName: "Ana", channelName: null, mentioned: true })?.body)
      .toBe("Ana te ha mencionado");
  });
});

describe("wantsNotification", () => {
  it("coincide con las condiciones de messageNotification", () => {
    expect(wantsNotification({ notifyMentions: true, notifyAll: false }, true)).toBe(true);
    expect(wantsNotification({ notifyMentions: true, notifyAll: false }, false)).toBe(false);
    expect(wantsNotification({ notifyMentions: false, notifyAll: false }, true)).toBe(false);
    expect(wantsNotification({ notifyMentions: false, notifyAll: true }, false)).toBe(true);
  });
});

describe("ChannelNames", () => {
  it("comparte una sola petición entre llamadas simultáneas", async () => {
    let resolve!: (v: { id: string; name: string }[]) => void;
    const fetchChannels = vi.fn(() => new Promise<{ id: string; name: string }[]>((r) => (resolve = r)));
    const names = new ChannelNames(fetchChannels);
    const a = names.name("s", "c1");
    const b = names.name("s", "c1");
    resolve([{ id: "c1", name: "general" }]);
    expect(await Promise.all([a, b])).toEqual(["general", "general"]);
    expect(fetchChannels).toHaveBeenCalledTimes(1);
  });

  it("clear() vacía la caché y descarta una respuesta en vuelo de antes", async () => {
    let resolve!: (v: { id: string; name: string }[]) => void;
    const fetchChannels = vi.fn(() => new Promise<{ id: string; name: string }[]>((r) => (resolve = r)));
    const names = new ChannelNames(fetchChannels);
    const first = names.name("s", "c1");
    names.clear();
    resolve([{ id: "c1", name: "general" }]);
    await first;
    const second = names.name("s", "c1");
    resolve([{ id: "c1", name: "general" }]);
    await second;
    expect(fetchChannels).toHaveBeenCalledTimes(2);
  });

  it("cachea por servidor y vuelve a pedir si el canal es nuevo o caduca", async () => {
    let now = 0;
    const fetchChannels = vi.fn(async () => [{ id: "c1", name: "general" }]);
    const names = new ChannelNames(fetchChannels, () => now);
    expect(await names.name("s", "c1")).toBe("general");
    expect(await names.name("s", "c1")).toBe("general");
    expect(fetchChannels).toHaveBeenCalledTimes(1);
    expect(await names.name("s", "c2")).toBeNull();
    expect(fetchChannels).toHaveBeenCalledTimes(2);
    now = 61_000;
    await names.name("s", "c1");
    expect(fetchChannels).toHaveBeenCalledTimes(3);
  });

  it("si la API falla devuelve null (o el último nombre conocido)", async () => {
    const fetchChannels = vi.fn().mockRejectedValue(new Error("x"));
    expect(await new ChannelNames(fetchChannels).name("s", "c1")).toBeNull();
  });
});
