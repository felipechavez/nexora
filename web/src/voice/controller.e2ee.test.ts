import { EventEmitter } from "node:events";
import { RoomEvent, Track, type Room } from "livekit-client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { VoiceController, type VoiceTarget } from "./controller";
import type { E2eeKit } from "./e2ee";

const SHARED = `ficticia-${crypto.randomUUID()}`;
const CHANNEL: VoiceTarget = { serverId: "s1", serverName: "Servidor", channelId: "ca", channelName: "secreto", e2ee: true };
const PLAIN: VoiceTarget = { serverId: "s1", serverName: "Servidor", channelId: "cb", channelName: "normal" };

interface FakePublication {
  isEncrypted: boolean;
  source: Track.Source;
  kind: Track.Kind;
  trackSid: string;
  isDesired: boolean;
  setSubscribed: ReturnType<typeof vi.fn>;
}
const publication = (isEncrypted: boolean, source = Track.Source.Microphone): FakePublication => ({
  isEncrypted, source, kind: Track.Kind.Audio, trackSid: `${source}-${isEncrypted}`, isDesired: false, setSubscribed: vi.fn(),
});

class FakeRemote {
  trackPublications = new Map<string, FakePublication>();
  constructor(readonly identity: string) {}
  getTrackPublication() {
    return undefined;
  }
}

/** Sala mínima: un EventEmitter con lo que usa el controlador y el cifrado local configurable. */
class FakeRoom extends EventEmitter {
  /** Si es false, `setE2EEEnabled(true)` no consigue activar el cifrado. */
  e2eeWorks = true;
  micCalls: boolean[] = [];
  screenCalls = 0;
  order: string[] = [];
  canPlaybackAudio = true;
  disconnect = vi.fn(async () => undefined);
  remoteParticipants = new Map<string, FakeRemote>();
  localParticipant = {
    identity: "yo",
    name: "Yo",
    isE2EEEnabled: false,
    permissions: undefined,
    setMicrophoneEnabled: async (on: boolean) => {
      this.micCalls.push(on);
      this.order.push(`mic:${on}`);
    },
    setScreenShareEnabled: async () => {
      this.screenCalls++;
      return undefined;
    },
    getTrackPublication: () => undefined,
    isMicrophoneEnabled: false,
  };
  async connect() {
    this.order.push("connect");
  }
  async setE2EEEnabled(enabled: boolean) {
    this.order.push(`e2ee:${enabled}`);
    if (this.e2eeWorks) this.localParticipant.isE2EEEnabled = enabled;
  }
  getActiveDevice() {
    return undefined;
  }
  async switchActiveDevice() {
    return true;
  }
  async startAudio() {
    return undefined;
  }
}

function setup(options: { supported?: boolean; configure?: (room: FakeRoom) => void; serverMode?: boolean } = {}) {
  // `options` es mutable: una prueba puede cambiar el modo que dice el servidor entre dos entradas.
  const rooms: FakeRoom[] = [];
  const kits: Array<{ channelId: string; password: string; terminate: ReturnType<typeof vi.fn> }> = [];
  const api = {
    // El servidor dice el modo real del canal: por defecto, el que tiene la prueba (el canal «ca» es e2ee).
    token: vi.fn(async (_serverId: string, channelId: string) => ({
      url: "ws://livekit.invalid", token: "prueba", room: "r", e2ee: options.serverMode ?? channelId === "ca",
    })),
    setMine: vi.fn<(serverId: string, selfMute: boolean, selfDeaf: boolean) => Promise<void>>(async () => undefined),
  };
  const createdWith: Array<E2eeKit | undefined> = [];
  const controller = new VoiceController(
    api,
    (kit) => {
      const room = new FakeRoom();
      options.configure?.(room);
      rooms.push(room);
      createdWith.push(kit);
      return room as unknown as Room;
    },
    async (channelId, password) => {
      const terminate = vi.fn();
      kits.push({ channelId, password, terminate });
      return { keyProvider: {} as E2eeKit["keyProvider"], worker: { terminate } as unknown as Worker };
    },
    () => options.supported ?? true,
  );
  live.push(controller);
  return { controller, api, rooms, kits, createdWith, options };
}

let live: VoiceController[] = [];
afterEach(() => {
  for (const c of live) c.detach();
  live = [];
  localStorage.clear();
  sessionStorage.clear();
  document.body.replaceChildren();
});

describe("VoiceController: canales con cifrado de extremo a extremo", () => {
  it("activa el cifrado antes de publicar el micrófono y deriva la clave con el canal y la contraseña", async () => {
    const { controller, rooms, kits, createdWith } = setup();
    await controller.join(CHANNEL, undefined, SHARED);

    expect(kits).toEqual([expect.objectContaining({ channelId: "ca", password: SHARED })]);
    expect(createdWith[0]).toBeDefined();
    expect(rooms[0]!.order).toEqual(["connect", "e2ee:true", "mic:true"]);
    expect(controller.getSnapshot()).toMatchObject({ status: "connected", e2ee: true });
    expect(controller.getSnapshot()?.encryption).toEqual({ yo: "encrypted" });
  });

  it("un canal normal no pide contraseña ni crea claves ni activa el cifrado", async () => {
    const { controller, rooms, kits, createdWith } = setup();
    await controller.join(PLAIN);
    expect(kits).toHaveLength(0);
    expect(createdWith[0]).toBeUndefined();
    expect(rooms[0]!.order).toEqual(["connect", "mic:true"]);
    expect(controller.getSnapshot()).toMatchObject({ status: "connected", e2ee: false, encryption: {} });
  });

  it("si el navegador no admite E2EE no entra ni pide token", async () => {
    const { controller, api, rooms } = setup({ supported: false });
    await controller.join(CHANNEL, undefined, SHARED);
    expect(api.token).not.toHaveBeenCalled();
    expect(rooms).toHaveLength(0);
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", canRetry: false, error: expect.stringMatching(/no lo admite/) });
  });

  it("si el servidor dice que el modo del canal es otro, no conecta ni publica y el reintento usa el del servidor", async () => {
    // El cliente creía que el canal era normal (lista desactualizada), pero ya es e2ee.
    const stale = setup({ serverMode: true });
    await stale.controller.join({ ...CHANNEL, e2ee: false });
    expect(stale.rooms).toHaveLength(0);
    expect(stale.kits).toHaveLength(0);
    expect(stale.controller.getSnapshot()).toMatchObject({ status: "disconnected", e2ee: true, canRetry: true, error: expect.stringMatching(/ha cambiado el cifrado/) });
    expect(stale.controller.hasPassword("ca")).toBe(false);

    // Al revés: creía que era e2ee y ya no lo es; no se usa la contraseña y el reintento entra normal.
    const { controller, rooms, kits } = setup({ serverMode: false });
    await controller.join(CHANNEL, undefined, SHARED);
    expect(rooms).toHaveLength(0);
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", e2ee: false });
    controller.retry();
    await vi.waitFor(() => expect(controller.getSnapshot()?.status).toBe("connected"));
    expect(kits).toHaveLength(0);
    expect(rooms[0]!.order).toEqual(["connect", "mic:true"]);
  });

  it("sin contraseña en memoria no entra a un canal cifrado", async () => {
    const { controller, api } = setup();
    await controller.join(CHANNEL);
    expect(api.token).not.toHaveBeenCalled();
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", error: expect.stringMatching(/hace falta la contraseña/) });
  });

  it("si el cifrado no queda activo se sale sin publicar nada", async () => {
    const { controller, rooms, kits } = setup({ configure: (room) => (room.e2eeWorks = false) });
    await controller.join(CHANNEL, undefined, SHARED);
    expect(rooms[0]!.micCalls).toEqual([]);
    expect(rooms[0]!.disconnect).toHaveBeenCalled();
    expect(kits[0]!.terminate).toHaveBeenCalled();
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", error: expect.stringMatching(/No se pudo activar el cifrado/) });
  });

  it("no comparte pantalla ni abre el micrófono si el cifrado local deja de estar activo", async () => {
    const { controller, rooms } = setup();
    await controller.join(CHANNEL, undefined, SHARED);
    const room = rooms[0]!;
    room.localParticipant.isE2EEEnabled = false;

    await controller.toggleScreenShare();
    expect(room.screenCalls).toBe(0);
    expect(controller.getSnapshot()?.screenNotice).toMatch(/cifrado/);

    room.micCalls.length = 0;
    controller.toggleMute(); // silenciar
    controller.toggleMute(); // volver a hablar: no debe abrir el micrófono sin cifrado
    await vi.waitFor(() => expect(controller.getSnapshot()?.notice).toMatch(/cifrado/));
    expect(room.micCalls.filter(Boolean)).toEqual([]);
  });

  it("con push-to-talk, pulsar el atajo no abre el micrófono si el cifrado local no está activo", async () => {
    const { controller, rooms } = setup();
    controller.setPushToTalk(true);
    await controller.join(CHANNEL, undefined, SHARED);
    const room = rooms[0]!;
    // Con PTT el micrófono no se abre al entrar (ni hace falta). Se pierde el cifrado local y se pulsa el atajo.
    expect(room.micCalls).toEqual([]);
    room.localParticipant.isE2EEEnabled = false;

    controller.pushToTalk(true);
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
    expect(room.micCalls.filter(Boolean)).toEqual([]);
    expect(controller.getSnapshot()).toMatchObject({ transmitting: false });
    controller.pushToTalk(false);
  });

  it("retira una pista propia que no conste como cifrada", async () => {
    const { controller, rooms } = setup();
    await controller.join(CHANNEL, undefined, SHARED);
    const room = rooms[0]!;
    room.micCalls.length = 0;
    room.emit(RoomEvent.LocalTrackPublished, { source: "microphone", isEncrypted: false });
    await vi.waitFor(() => expect(room.micCalls).toContain(false));
    expect(controller.getSnapshot()?.notice).toMatch(/cifrado/);
  });

  describe("estado de cifrado por participante", () => {
    async function inRoom() {
      const s = setup();
      await s.controller.join(CHANNEL, undefined, SHARED);
      const room = s.rooms[0]!;
      const ana = new FakeRemote("ana");
      room.remoteParticipants.set("ana", ana);
      return { ...s, room, ana };
    }

    it("marca como cifrado a quien publica todo cifrado y como sin cifrar a quien no", async () => {
      const { controller, room, ana } = await inRoom();
      ana.trackPublications.set("m", publication(true));
      room.emit(RoomEvent.ParticipantConnected, ana);
      expect(controller.getSnapshot()?.encryption).toEqual({ yo: "encrypted", ana: "encrypted" });

      ana.trackPublications.set("s", publication(false, Track.Source.ScreenShare));
      room.emit(RoomEvent.TrackPublished, {}, ana);
      expect(controller.getSnapshot()?.encryption.ana).toBe("plain");
    });

    it("un error de descifrado de un participante lo marca como fallido hasta que se va", async () => {
      const { controller, room, ana } = await inRoom();
      ana.trackPublications.set("m", publication(true));
      room.emit(RoomEvent.EncryptionError, new Error("InvalidKey: fallo"), ana);
      expect(controller.getSnapshot()?.encryption.ana).toBe("failed");

      room.remoteParticipants.delete("ana");
      room.emit(RoomEvent.ParticipantDisconnected, ana);
      expect(controller.getSnapshot()?.encryption.ana).toBeUndefined();
    });

    it("solo los errores de clave cuentan como «¿contraseña distinta?»; los internos del worker no acusan a nadie", async () => {
      const { controller, room, ana } = await inRoom();
      ana.trackPublications.set("m", publication(true));
      room.emit(RoomEvent.EncryptionError, new Error("InternalError: no active decrypt transform for encrypted track"), ana);
      expect(controller.getSnapshot()?.encryption.ana).not.toBe("failed");
      room.emit(RoomEvent.EncryptionError, new Error("MissingKey: key set not found"), ana);
      expect(controller.getSnapshot()?.encryption.ana).toBe("failed");
    });

    it("una suscripción nueva a su micrófono vuelve a evaluar el fallo (se limpia si ya se descifra)", async () => {
      const { controller, room, ana } = await inRoom();
      const mic = publication(true);
      ana.trackPublications.set("m", mic);
      room.emit(RoomEvent.EncryptionError, new Error("InvalidKey: Decryption failed"), ana);
      expect(controller.getSnapshot()?.encryption.ana).toBe("failed");

      const element = document.createElement("audio");
      const track = { kind: Track.Kind.Audio, sid: "t", attach: () => element, detach: () => [element] };
      room.emit(RoomEvent.TrackSubscribed, track, mic, ana);
      expect(controller.getSnapshot()?.encryption.ana).toBe("encrypted");
      // Si sigue sin poderse descifrar, el worker vuelve a avisar y se vuelve a marcar.
      room.emit(RoomEvent.EncryptionError, new Error("InvalidKey: Decryption failed"), ana);
      expect(controller.getSnapshot()?.encryption.ana).toBe("failed");
    });

    it("no se suscribe a una pista sin cifrar ni la reproduce si llega, y avisa", async () => {
      const { controller, room, ana } = await inRoom();
      const plain = publication(false);
      ana.trackPublications.set("m", plain);
      room.emit(RoomEvent.ParticipantConnected, ana);
      expect(plain.setSubscribed).not.toHaveBeenCalledWith(true);
      expect(controller.getSnapshot()?.encryption.ana).toBe("plain");

      // Aunque el servidor la entregue, no se adjunta.
      const element = document.createElement("audio");
      const attach = vi.fn(() => element);
      room.emit(RoomEvent.TrackSubscribed, { kind: Track.Kind.Audio, sid: "t", attach, detach: () => [] }, plain, ana);
      expect(attach).not.toHaveBeenCalled();
      expect(document.querySelectorAll("[data-voice-audio] audio")).toHaveLength(0);
      expect(plain.setSubscribed).toHaveBeenCalledWith(false);

      // Las cifradas sí se piden.
      const good = publication(true, Track.Source.Microphone);
      good.trackSid = "otra";
      ana.trackPublications.set("g", good);
      room.emit(RoomEvent.TrackPublished, good, ana);
      expect(good.setSubscribed).toHaveBeenCalledWith(true);
    });

    it("un error sin participante, o del propio usuario, no marca a nadie", async () => {
      const { controller, room } = await inRoom();
      room.emit(RoomEvent.EncryptionError, new Error("InvalidKey: fallo"), undefined);
      room.emit(RoomEvent.EncryptionError, new Error("InvalidKey: fallo"), { identity: "yo" });
      expect(controller.getSnapshot()?.encryption).toEqual({ yo: "encrypted" });
    });
  });

  describe("la contraseña solo vive en memoria", () => {
    it("no aparece en el estado, en el almacenamiento ni en la consola", async () => {
      const spies = (["log", "info", "warn", "error", "debug"] as const).map((m) => vi.spyOn(console, m));
      const { controller, api, rooms } = setup();
      await controller.join(CHANNEL, undefined, SHARED);
      rooms[0]!.emit(RoomEvent.EncryptionError, new Error("InvalidKey: fallo"), { identity: "ana" });

      expect(JSON.stringify(controller.getSnapshot())).not.toContain(SHARED);
      expect(JSON.stringify(api.token.mock.calls)).not.toContain(SHARED);
      expect(JSON.stringify({ ...localStorage })).not.toContain(SHARED);
      expect(JSON.stringify({ ...sessionStorage })).not.toContain(SHARED);
      for (const spy of spies) expect(JSON.stringify(spy.mock.calls)).not.toContain(SHARED);
    });

    it("se conserva al reintentar el mismo canal y se olvida al salir, al cambiar de canal y al perder el acceso", async () => {
      const { controller, rooms, kits } = setup();
      await controller.join(CHANNEL, undefined, SHARED);
      expect(controller.hasPassword("ca")).toBe(true);

      rooms[0]!.emit(RoomEvent.Disconnected, undefined);
      expect(controller.getSnapshot()?.status).toBe("disconnected");
      expect(controller.hasPassword("ca")).toBe(true);
      controller.retry();
      await vi.waitFor(() => expect(controller.getSnapshot()?.status).toBe("connected"));
      expect(kits.map((k) => k.password)).toEqual([SHARED, SHARED]);

      controller.leave();
      expect(controller.hasPassword("ca")).toBe(false);

      await controller.join(CHANNEL, undefined, SHARED);
      await controller.join(PLAIN);
      expect(controller.hasPassword("ca")).toBe(false);

      await controller.join(CHANNEL, undefined, SHARED);
      controller.terminate("Has perdido el acceso.");
      expect(controller.hasPassword("ca")).toBe(false);
    });

    it("reintroducir la contraseña vuelve a entrar al mismo canal con la nueva", async () => {
      const { controller, rooms, kits } = setup();
      await controller.join(CHANNEL, undefined, SHARED);
      await controller.join(CHANNEL, undefined, "otra-contrasena-123");

      expect(rooms).toHaveLength(2);
      expect(rooms[0]!.disconnect).toHaveBeenCalled();
      expect(kits.map((k) => k.password)).toEqual([SHARED, "otra-contrasena-123"]);
      expect(controller.getSnapshot()?.status).toBe("connected");
    });
  });

  it("si un administrador cambia el cifrado, la sesión se cierra y el reintento usa el modo nuevo", async () => {
    const { controller, rooms, kits, options } = setup();
    await controller.join(CHANNEL, undefined, SHARED);

    options.serverMode = false; // el administrador ya lo cambió en el servidor
    controller.updateChannelMode("ca", false);
    expect(rooms[0]!.disconnect).toHaveBeenCalled();
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", e2ee: false, canRetry: true, error: expect.stringMatching(/ha cambiado el cifrado/) });
    expect(controller.hasPassword("ca")).toBe(false);

    controller.retry();
    await vi.waitFor(() => expect(controller.getSnapshot()?.status).toBe("connected"));
    expect(kits).toHaveLength(1); // la segunda entrada ya no es cifrada
    expect(controller.getSnapshot()?.e2ee).toBe(false);

    controller.updateChannelMode("ca", false); // sin cambio de modo: no hace nada
    expect(controller.getSnapshot()?.status).toBe("connected");
    controller.updateChannelMode("otro", true); // otro canal: tampoco
    expect(controller.getSnapshot()?.status).toBe("connected");
  });
});
