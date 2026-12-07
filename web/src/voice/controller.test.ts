import { EventEmitter } from "node:events";
import { DisconnectReason, RoomEvent, Track, type Room } from "livekit-client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../api/errors";
import { VoiceController, type VoiceTarget } from "./controller";

/** Promesa que se resuelve o rechaza a mano. */
function deferred<T = void>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

/** Sala de LiveKit mínima: un EventEmitter con lo que usa el controlador. */
class FakeRoom extends EventEmitter {
  connectGate: ReturnType<typeof deferred<void>> | null = null;
  micGate: ReturnType<typeof deferred<void>> | null = null;
  micEnabled = false;
  micCalls: boolean[] = [];
  /** Al cortar el micrófono, falla y la pista sigue viva. */
  micDisableFails = false;
  micEnableError: Error | null = null;
  connects = 0;
  canPlaybackAudio = true;
  disconnect = vi.fn(async () => undefined);
  localParticipant = {
    setMicrophoneEnabled: async (on: boolean) => {
      this.micCalls.push(on);
      if (this.micGate && !on) await this.micGate.promise;
      if (!on && this.micDisableFails) throw new Error("no se pudo cortar");
      if (on && this.micEnableError) throw this.micEnableError;
      this.micEnabled = on;
    },
    get isMicrophoneEnabled() {
      return room_(this).micEnabled;
    },
  };
  async connect() {
    this.connects++;
    if (this.connectGate) await this.connectGate.promise;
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
const owners = new WeakMap<object, FakeRoom>();
const room_ = (participant: object) => owners.get(participant)!;

const A: VoiceTarget = { serverId: "s1", serverName: "Servidor", channelId: "ca", channelName: "sala-a" };
const B: VoiceTarget = { serverId: "s1", serverName: "Servidor", channelId: "cb", channelName: "sala-b" };

function setup(configure?: (room: FakeRoom, index: number) => void) {
  const rooms: FakeRoom[] = [];
  const api = {
    token: vi.fn(async () => ({ url: "ws://livekit.invalid", token: ["ficticio", "1"].join("-"), room: "r" })),
    setMine: vi.fn<(serverId: string, selfMute: boolean, selfDeaf: boolean) => Promise<void>>(async () => undefined),
  };
  const controller = new VoiceController(api, () => {
    const room = new FakeRoom();
    owners.set(room.localParticipant, room);
    configure?.(room, rooms.length);
    rooms.push(room);
    return room as unknown as Room;
  });
  return { controller, api, rooms };
}

function audioTrack(id: string) {
  const element = document.createElement("audio");
  return {
    element,
    track: { kind: Track.Kind.Audio, sid: id, attach: () => element, detach: () => { element.remove(); return [element]; } },
  };
}

function subscribe(room: FakeRoom, id: string) {
  const { element, track } = audioTrack(id);
  room.emit(RoomEvent.TrackSubscribed, track, { trackSid: id }, { identity: "otro" });
  return element;
}

let live: VoiceController[] = [];
afterEach(() => {
  for (const c of live) c.detach();
  live = [];
  vi.useRealTimers();
  document.body.replaceChildren();
});
function start(configure?: (room: FakeRoom, index: number) => void) {
  const s = setup(configure);
  live.push(s.controller);
  return s;
}

describe("VoiceController: entrada y cambio de canal", () => {
  it("un cambio rápido de canal descarta el connect tardío y desconecta la sala sobrante", async () => {
    const gate = deferred();
    const { controller, rooms } = start((room, i) => {
      if (i === 0) room.connectGate = gate;
    });

    const first = controller.join(A);
    await vi.waitFor(() => expect(rooms[0]?.connects).toBe(1));
    const second = controller.join(B);
    await vi.waitFor(() => expect(rooms).toHaveLength(2));
    gate.resolve();
    await Promise.all([first, second]);

    expect(rooms[0]!.disconnect).toHaveBeenCalled();
    expect(rooms[0]!.listenerCount(RoomEvent.Disconnected)).toBe(0);
    expect(rooms[1]!.disconnect).not.toHaveBeenCalled();
    expect(controller.getSnapshot()).toMatchObject({ channelId: "cb", status: "connected" });
  });

  it("un token que llega tarde de un canal anterior no crea sala", async () => {
    const slow = deferred<{ url: string; token: string; room: string }>();
    const { controller, api, rooms } = start();
    api.token.mockImplementationOnce(() => slow.promise);

    const first = controller.join(A);
    await vi.waitFor(() => expect(api.token).toHaveBeenCalledTimes(1));
    await controller.join(B);
    slow.resolve({ url: "ws://livekit.invalid", token: "tarde", room: "r" });
    await first;

    expect(rooms).toHaveLength(1);
    expect(controller.getSnapshot()?.channelId).toBe("cb");
  });

  it("volver a pulsar el canal en el que ya estás no hace nada", async () => {
    const { controller, api } = start();
    await controller.join(A);
    await controller.join(A);
    expect(api.token).toHaveBeenCalledTimes(1);
  });

  it("al cambiar de canal o volver a entrar se hereda el silencio: el micrófono sigue cerrado", async () => {
    const { controller, api, rooms } = start();
    await controller.join(A);
    controller.toggleMute();
    await vi.waitFor(() => expect(controller.getSnapshot()?.muted).toBe(true));

    await controller.join(B);
    expect(controller.getSnapshot()).toMatchObject({ channelId: "cb", status: "connected", muted: true });
    expect(rooms[1]!.micCalls).toEqual([]);
    await vi.waitFor(() => expect(api.setMine).toHaveBeenLastCalledWith("s1", true, false));
  });

  it("sin micrófono entra solo escuchando y se anuncia silenciado", async () => {
    const denied = Object.assign(new Error("x"), { name: "NotAllowedError" });
    const { controller, api } = start((room) => {
      room.micEnableError = denied;
    });
    await controller.join(A);
    expect(controller.getSnapshot()).toMatchObject({ status: "connected", listenOnly: true, muted: true });
    expect(controller.getSnapshot()?.notice).toMatch(/solo escuchando/);
    await vi.waitFor(() => expect(api.setMine).toHaveBeenCalledWith("s1", true, false));
  });
});

describe("VoiceController: aviso de estado a la API", () => {
  it("envía siempre el último estado deseado y reintenta ante 409 y 429", async () => {
    vi.useFakeTimers();
    const { controller, api } = start();
    api.setMine
      .mockRejectedValueOnce(new ApiError(409, "Conflicto", ""))
      .mockRejectedValueOnce(new ApiError(429, "Límite", ""));
    await controller.join(A);

    controller.toggleMute();
    await vi.advanceTimersByTimeAsync(0);
    expect(api.setMine).toHaveBeenCalledTimes(1);
    expect(api.setMine).toHaveBeenLastCalledWith("s1", true, false);

    // Mientras espera el reintento cambia el estado deseado: el siguiente envío ya lleva el nuevo.
    controller.toggleDeafen();
    await vi.advanceTimersByTimeAsync(500);
    expect(api.setMine).toHaveBeenCalledTimes(2);
    expect(api.setMine).toHaveBeenLastCalledWith("s1", true, true);

    await vi.advanceTimersByTimeAsync(5000);
    expect(api.setMine).toHaveBeenCalledTimes(3);
    expect(api.setMine).toHaveBeenLastCalledWith("s1", true, true);

    await vi.advanceTimersByTimeAsync(20_000);
    expect(api.setMine).toHaveBeenCalledTimes(3);
    expect(controller.getSnapshot()?.notice).toBeNull();
  });

  it("si agota los reintentos avisa al usuario y no deja el estado local incoherente", async () => {
    vi.useFakeTimers();
    const { controller, api } = start();
    api.setMine.mockRejectedValue(new ApiError(500, "Error", "fallo"));
    await controller.join(A);

    controller.toggleMute();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(api.setMine).toHaveBeenCalledTimes(8);
    expect(controller.getSnapshot()).toMatchObject({ muted: true });
    expect(controller.getSnapshot()?.notice).toMatch(/No se pudo avisar/);
  });
});

describe("VoiceController: silenciar y ensordecer", () => {
  it("ensordecer silencia el audio remoto y el micrófono; al quitarlo se restaura el silencio previo", async () => {
    const { controller, rooms, api } = start();
    await controller.join(A);
    const room = rooms[0]!;
    const element = subscribe(room, "T1");
    expect(element.muted).toBe(false);

    controller.toggleMute();
    await vi.waitFor(() => expect(controller.getSnapshot()?.muted).toBe(true));
    controller.toggleDeafen();
    await vi.waitFor(() => expect(controller.getSnapshot()?.deafened).toBe(true));
    expect(element.muted).toBe(true);
    expect(room.micEnabled).toBe(false);
    await vi.waitFor(() => expect(api.setMine).toHaveBeenLastCalledWith("s1", true, true));

    // Una pista que llega estando ensordecido también nace silenciada.
    expect(subscribe(room, "T2").muted).toBe(true);

    controller.toggleDeafen();
    await vi.waitFor(() => expect(controller.getSnapshot()?.deafened).toBe(false));
    expect(element.muted).toBe(false);
    expect(controller.getSnapshot()?.muted).toBe(true);
    expect(room.micEnabled).toBe(false);
    await vi.waitFor(() => expect(api.setMine).toHaveBeenLastCalledWith("s1", true, false));
  });

  it("ensordecer corta el audio remoto sin esperar al micrófono", async () => {
    const { controller, rooms } = start();
    await controller.join(A);
    const room = rooms[0]!;
    const element = subscribe(room, "T1");
    room.micGate = deferred();

    controller.toggleDeafen();
    await vi.waitFor(() => expect(element.muted).toBe(true));
    expect(room.micEnabled).toBe(true); // el micrófono aún no se ha cortado
    room.micGate.resolve();
    await vi.waitFor(() => expect(room.micEnabled).toBe(false));
  });

  it("si no se puede cortar el micrófono no se anuncia un silencio falso y se deshace el cambio", async () => {
    const { controller, rooms, api } = start();
    await controller.join(A);
    const room = rooms[0]!;
    const element = subscribe(room, "T1");
    room.micDisableFails = true;

    controller.toggleDeafen();
    await vi.waitFor(() => expect(controller.getSnapshot()?.notice).toMatch(/sigue activo/));
    expect(controller.getSnapshot()).toMatchObject({ muted: false, deafened: false });
    expect(element.muted).toBe(false);
    await vi.waitFor(() => expect(api.setMine).toHaveBeenLastCalledWith("s1", false, false));
    expect(api.setMine).not.toHaveBeenCalledWith("s1", true, expect.anything());
  });
});

describe("VoiceController: cierre", () => {
  it("terminate (pierde el servidor o el canal) deja el aviso, sin volver a entrar", async () => {
    const { controller, api, rooms } = start();
    await controller.join(A);
    controller.terminate("Has perdido el acceso.");

    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", canRetry: false, error: "Has perdido el acceso." });
    expect(rooms[0]!.disconnect).toHaveBeenCalled();
    controller.retry();
    expect(api.token).toHaveBeenCalledTimes(1);
  });

  it("una desconexión con motivo informa, no reconecta sola y permite volver a entrar", async () => {
    const { controller, api, rooms } = start();
    await controller.join(A);
    rooms[0]!.emit(RoomEvent.Disconnected, DisconnectReason.PARTICIPANT_REMOVED);

    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", canRetry: true });
    expect(controller.getSnapshot()?.error).toMatch(/sacado/);
    expect(api.token).toHaveBeenCalledTimes(1);

    controller.retry();
    await vi.waitFor(() => expect(controller.getSnapshot()?.status).toBe("connected"));
    expect(api.token).toHaveBeenCalledTimes(2);
  });

  it("un fallo de connect informa y deja volver a entrar", async () => {
    const { controller } = start((room) => {
      room.connectGate = deferred();
      room.connectGate.promise.catch(() => undefined);
      room.connectGate.reject(new Error("sin red"));
    });
    await controller.join(A);
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", canRetry: true });
    expect(controller.getSnapshot()?.error).toMatch(/No se pudo conectar/);
  });

  it("leave desconecta la sala, quita la sesión y limpia los <audio>", async () => {
    const { controller, rooms } = start();
    await controller.join(A);
    subscribe(rooms[0]!, "T1");
    expect(document.querySelectorAll("[data-voice-audio] audio")).toHaveLength(1);

    controller.leave();
    await vi.waitFor(() => expect(rooms[0]!.disconnect).toHaveBeenCalled());
    expect(controller.getSnapshot()).toBeNull();
    expect(document.querySelectorAll("[data-voice-audio] audio")).toHaveLength(0);
  });

  it("al quitar una pista (TrackUnsubscribed) se retira su <audio>", async () => {
    const { controller, rooms } = start();
    await controller.join(A);
    const { track } = audioTrack("T9");
    const element = track.attach();
    document.body.appendChild(element);
    rooms[0]!.emit(RoomEvent.TrackUnsubscribed, track, { trackSid: "T9" });
    expect(element.isConnected).toBe(false);
  });
});

describe("VoiceController: nombres", () => {
  it("updateNames actualiza canal y servidor solo si son los de la sesión", async () => {
    const { controller } = start();
    await controller.join(A);
    controller.updateNames({ serverId: "s1", channelId: "ca", channelName: "nuevo" });
    controller.updateNames({ serverId: "s1", serverName: "Otro nombre" });
    controller.updateNames({ serverId: "s1", channelId: "otro", channelName: "ignorado" });
    controller.updateNames({ serverId: "s2", serverName: "ignorado" });
    expect(controller.getSnapshot()).toMatchObject({ channelName: "nuevo", serverName: "Otro nombre" });
  });
});
