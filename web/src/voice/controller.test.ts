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

/** Pista de captura propia: lo único que se comprueba es que se detiene (el indicador del navegador se apaga). */
class FakeMediaTrack {
  readyState: "live" | "ended" = "live";
  stop() {
    this.readyState = "ended";
  }
}

interface FakePublication {
  source: Track.Source;
  kind: Track.Kind;
  trackSid: string;
  isDesired: boolean;
  track?: { mediaStreamTrack?: FakeMediaTrack; attach: ReturnType<typeof vi.fn>; detach: ReturnType<typeof vi.fn>; kind: Track.Kind; sid: string };
  setSubscribed: ReturnType<typeof vi.fn>;
}

class FakeRemote {
  trackPublications = new Map<string, FakePublication>();
  constructor(readonly identity: string, readonly name: string) {}
  getTrackPublication(source: Track.Source) {
    return [...this.trackPublications.values()].find((p) => p.source === source);
  }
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
  connectOptions: unknown;
  disconnect = vi.fn(async () => undefined);
  remoteParticipants = new Map<string, FakeRemote>();
  /** Pistas de pantalla propias vivas. */
  screen: { video?: FakePublication; audio?: FakePublication } = {};
  /** Error al abrir el diálogo de pantalla (p. ej. cancelación). */
  screenError: Error | null = null;
  /** El navegador concede audio del sistema. */
  screenAudio = true;
  screenCalls: unknown[][] = [];
  localParticipant = {
    identity: "yo",
    name: "Yo",
    /** Permisos de publicación que dio LiveKit; undefined = sin restricciones conocidas. */
    permissions: undefined as { canPublish?: boolean; canPublishSources?: number[] } | undefined,
    setScreenShareEnabled: async (on: boolean, capture?: unknown, publish?: unknown) => {
      this.screenCalls.push([on, capture, publish]);
      if (on) {
        if (this.screenError) throw this.screenError;
        const make = (source: Track.Source, kind: Track.Kind): FakePublication => ({
          source, kind, trackSid: `local-${source}`, isDesired: true, setSubscribed: vi.fn(),
          track: { mediaStreamTrack: new FakeMediaTrack(), attach: vi.fn(), detach: vi.fn(), kind, sid: `local-${source}` },
        });
        this.screen.video = make(Track.Source.ScreenShare, Track.Kind.Video);
        if (this.screenAudio) this.screen.audio = make(Track.Source.ScreenShareAudio, Track.Kind.Audio);
        this.emit(RoomEvent.LocalTrackPublished, this.screen.video);
        return this.screen.video;
      }
      for (const key of ["video", "audio"] as const) {
        const pub = this.screen[key];
        if (!pub) continue;
        pub.track!.mediaStreamTrack!.stop();
        delete this.screen[key];
        this.emit(RoomEvent.LocalTrackUnpublished, pub);
      }
      return undefined;
    },
    getTrackPublication: (source: Track.Source) =>
      source === Track.Source.ScreenShare ? this.screen.video : source === Track.Source.ScreenShareAudio ? this.screen.audio : undefined,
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
  async connect(_url?: string, _token?: string, options?: unknown) {
    this.connectOptions = options;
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
    token: vi.fn(async () => ({ url: "ws://livekit.invalid", token: "prueba", room: "r", e2ee: false })),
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

/** Simula lo que hace el SDK cuando el usuario pulsa «Dejar de compartir» en la barra del navegador. */
function endFromBrowser(room: FakeRoom) {
  const video = room.screen.video!;
  video.track!.mediaStreamTrack!.stop();
  delete room.screen.video;
  room.emit(RoomEvent.LocalTrackUnpublished, video);
}

/** Un participante remoto con su micrófono y, opcionalmente, una pantalla (con o sin audio). */
function addRemote(room: FakeRoom, identity: string, opts: { screen?: boolean; screenAudio?: boolean } = {}) {
  const remote = new FakeRemote(identity, `Nombre ${identity}`);
  const add = (source: Track.Source, kind: Track.Kind) => {
    const pub: FakePublication = {
      source, kind, trackSid: `${identity}-${source}`, isDesired: false,
      setSubscribed: vi.fn(function (this: FakePublication, value: boolean) { this.isDesired = value; }),
    };
    remote.trackPublications.set(pub.trackSid, pub);
    return pub;
  };
  const mic = add(Track.Source.Microphone, Track.Kind.Audio);
  const video = opts.screen ? add(Track.Source.ScreenShare, Track.Kind.Video) : undefined;
  const audio = opts.screenAudio ? add(Track.Source.ScreenShareAudio, Track.Kind.Audio) : undefined;
  room.remoteParticipants.set(identity, remote);
  room.emit(RoomEvent.ParticipantConnected, remote);
  return { remote, mic, video, audio };
}

/** La pista llega (el servidor ya la suscribió): se emite TrackSubscribed como el SDK. */
function deliver(room: FakeRoom, remote: FakeRemote, pub: FakePublication) {
  const track = pub.kind === Track.Kind.Video
    ? { kind: Track.Kind.Video, sid: pub.trackSid, attach: vi.fn(), detach: vi.fn() }
    : audioTrack(pub.trackSid).track;
  pub.track = track as FakePublication["track"];
  room.emit(RoomEvent.TrackSubscribed, track, pub, remote);
  return track;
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
    const slow = deferred<{ url: string; token: string; room: string; e2ee: boolean }>();
    const { controller, api, rooms } = start();
    api.token.mockImplementationOnce(() => slow.promise);

    const first = controller.join(A);
    await vi.waitFor(() => expect(api.token).toHaveBeenCalledTimes(1));
    await controller.join(B);
    slow.resolve({ url: "ws://livekit.invalid", token: "tarde", room: "r", e2ee: false });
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

describe("VoiceController: pantalla compartida", () => {
  const connected = async (configure?: (room: FakeRoom) => void) => {
    const s = start((room) => configure?.(room));
    await s.controller.join(A);
    return { ...s, room: s.rooms[0]! };
  };

  it("entra con suscripción manual y la Room se crea con las opciones por defecto del controlador", async () => {
    const { room } = await connected();
    expect(room.connectOptions).toEqual({ autoSubscribe: false });
  });

  it("compartir publica con audio, detalle y simulcast; dejar de compartir detiene la captura", async () => {
    const { controller, room } = await connected();
    await controller.toggleScreenShare();

    expect(controller.getSnapshot()).toMatchObject({ screenSharing: true, screenPending: false, screenNotice: null });
    const [on, capture, publish] = room.screenCalls[0] as [boolean, Record<string, unknown>, { simulcast: boolean; screenShareSimulcastLayers: unknown[] }];
    expect(on).toBe(true);
    expect(capture).toMatchObject({ audio: true, contentHint: "detail" });
    expect(publish.simulcast).toBe(true);
    expect(publish.screenShareSimulcastLayers.length).toBeGreaterThan(0);
    expect(controller.getSnapshot()?.streams).toEqual([{ userId: "yo", name: "Yo", local: true, audio: true, live: true }]);
    const tracks = [room.screen.video!.track!.mediaStreamTrack!, room.screen.audio!.track!.mediaStreamTrack!];

    await controller.toggleScreenShare();
    expect(controller.getSnapshot()).toMatchObject({ screenSharing: false, streams: [] });
    expect(tracks.map((t) => t.readyState)).toEqual(["ended", "ended"]);
  });

  it("si el navegador no da audio del sistema se publica solo el vídeo y se avisa con discreción", async () => {
    const { controller, room } = await connected((r) => {
      r.screenAudio = false;
    });
    await controller.toggleScreenShare();
    expect(controller.getSnapshot()).toMatchObject({ screenSharing: true, streams: [{ audio: false }] });
    expect(controller.getSnapshot()?.screenNotice).toMatch(/solo el vídeo/);
    expect(controller.getSnapshot()?.error).toBeNull();
    expect(room.screen.audio).toBeUndefined();
  });

  it("cancelar el diálogo del navegador no es un error ni deja aviso", async () => {
    const { controller } = await connected((r) => {
      r.screenError = Object.assign(new Error("cancelado"), { name: "NotAllowedError" });
    });
    await controller.toggleScreenShare();
    expect(controller.getSnapshot()).toMatchObject({ screenSharing: false, screenPending: false, screenNotice: null, error: null, status: "connected" });
  });

  it("un fallo real al iniciar deja un aviso discreto y se puede reintentar", async () => {
    const { controller, room } = await connected((r) => {
      r.screenError = Object.assign(new Error("x"), { name: "NotReadableError" });
    });
    await controller.toggleScreenShare();
    expect(controller.getSnapshot()?.screenNotice).toMatch(/No se pudo compartir/);
    expect(controller.getSnapshot()?.error).toBeNull();

    room.screenError = null;
    await controller.toggleScreenShare();
    expect(controller.getSnapshot()).toMatchObject({ screenSharing: true, screenNotice: null });
  });

  it("si el usuario deja de compartir desde la barra del navegador, la interfaz se actualiza y se corta también el audio", async () => {
    const { controller, room } = await connected();
    await controller.toggleScreenShare();
    const audio = room.screen.audio!.track!.mediaStreamTrack!;

    endFromBrowser(room);
    await vi.waitFor(() => expect(controller.getSnapshot()?.screenSharing).toBe(false));
    expect(controller.getSnapshot()?.streams).toEqual([]);
    expect(audio.readyState).toBe("ended");
    expect(room.screen.audio).toBeUndefined();
  });

  it("solo se suscribe al vídeo y al audio de pantalla de quien se está mirando; el micrófono siempre", async () => {
    const { controller, room } = await connected();
    const ana = addRemote(room, "ana", { screen: true, screenAudio: true });
    const beto = addRemote(room, "beto", { screen: true });

    expect(ana.mic.isDesired).toBe(true);
    expect(beto.mic.isDesired).toBe(true);
    for (const pub of [ana.video!, ana.audio!, beto.video!]) expect(pub.isDesired).toBe(false);
    expect(controller.getSnapshot()?.streams.map((s) => s.userId)).toEqual(["ana", "beto"]);
    expect(controller.getSnapshot()?.watching).toBeNull();

    controller.watch("ana");
    expect(controller.getSnapshot()?.watching).toBe("ana");
    expect([ana.video!.isDesired, ana.audio!.isDesired, beto.video!.isDesired]).toEqual([true, true, false]);

    // Cambiar de transmisión suelta la anterior y pide la nueva.
    controller.watch("beto");
    expect([ana.video!.isDesired, ana.audio!.isDesired, beto.video!.isDesired]).toEqual([false, false, true]);

    controller.watch(null);
    expect([ana.video!.isDesired, ana.audio!.isDesired, beto.video!.isDesired]).toEqual([false, false, false]);
    expect(ana.mic.isDesired).toBe(true);
    // El micrófono no se pide dos veces.
    expect(ana.mic.setSubscribed).toHaveBeenCalledTimes(1);
  });

  it("no se puede mirar una transmisión que no existe, y mirar la propia no suscribe nada", async () => {
    const { controller, room } = await connected();
    const ana = addRemote(room, "ana", { screen: true });
    controller.watch("fantasma");
    expect(controller.getSnapshot()?.watching).toBeNull();

    await controller.toggleScreenShare();
    controller.watch("yo");
    expect(controller.getSnapshot()?.watching).toBe("yo");
    expect(ana.video!.setSubscribed).not.toHaveBeenCalled();
  });

  it("si la transmisión que se miraba termina, se deja de mirar y se suelta el vídeo", async () => {
    const { controller, room } = await connected();
    const ana = addRemote(room, "ana", { screen: true, screenAudio: true });
    controller.watch("ana");
    const sink = document.createElement("video");
    const release = controller.attachVideo("ana", sink);
    const track = deliver(room, ana.remote, ana.video!);
    expect(track.attach).toHaveBeenCalledWith(sink);
    expect(controller.getSnapshot()?.streams[0]).toMatchObject({ userId: "ana", live: true });

    ana.remote.trackPublications.delete(ana.video!.trackSid);
    ana.remote.trackPublications.delete(ana.audio!.trackSid);
    room.emit(RoomEvent.TrackUnpublished, ana.video!, ana.remote);
    expect(controller.getSnapshot()).toMatchObject({ watching: null, streams: [] });
    release();
    expect(track.detach).toHaveBeenCalledWith(sink);
  });

  it("el vídeo se pinta en el elemento aunque este se monte antes de que llegue la pista", async () => {
    const { controller, room } = await connected();
    const ana = addRemote(room, "ana", { screen: true });
    controller.watch("ana");
    const sink = document.createElement("video");
    controller.attachVideo("ana", sink);
    expect(controller.getSnapshot()?.streams[0]?.live).toBe(false);

    const track = deliver(room, ana.remote, ana.video!);
    expect(track.attach).toHaveBeenCalledWith(sink);
    expect(controller.getSnapshot()?.streams[0]?.live).toBe(true);
  });

  it("el audio de la pantalla se reproduce al verla y ensordecer lo silencia, junto al resto", async () => {
    const { controller, room } = await connected();
    const ana = addRemote(room, "ana", { screen: true, screenAudio: true });
    controller.watch("ana");
    const mic = deliver(room, ana.remote, ana.mic);
    const screenAudio = deliver(room, ana.remote, ana.audio!);
    const elements = [...document.querySelectorAll<HTMLAudioElement>("[data-voice-audio] audio")];
    // audioTrack().attach devuelve su propio elemento: se comprueba contra el contenedor oculto.
    expect(elements).toHaveLength(2);
    expect(elements.every((e) => !e.muted)).toBe(true);
    expect(mic.sid).not.toBe(screenAudio.sid);

    controller.toggleDeafen();
    await vi.waitFor(() => expect(controller.getSnapshot()?.deafened).toBe(true));
    expect(elements.every((e) => e.muted)).toBe(true);

    // Un audio de pantalla que llega estando ensordecido nace silenciado.
    controller.watch(null);
    const beto = addRemote(room, "beto", { screen: true, screenAudio: true });
    controller.watch("beto");
    deliver(room, beto.remote, beto.audio!);
    const all = [...document.querySelectorAll<HTMLAudioElement>("[data-voice-audio] audio")];
    // Al dejar de ver a ana su audio de pantalla se suelta ya; quedan su micrófono y el audio de pantalla de beto.
    expect(all).toHaveLength(2);
    expect(all.every((e) => e.muted)).toBe(true);
  });

  it("«Ver» antes de entrar abre la transmisión en cuanto la sala la publica", async () => {
    const { controller, rooms } = start();
    const joining = controller.join(A, "ana");
    await vi.waitFor(() => expect(rooms).toHaveLength(1));
    // La transmisión ya existía al entrar: aparece con el primer ParticipantConnected.
    const room = rooms[0]!;
    addRemote(room, "ana", { screen: true });
    await joining;
    expect(controller.getSnapshot()?.watching).toBe("ana");
    expect(room.remoteParticipants.get("ana")!.getTrackPublication(Track.Source.ScreenShare)).toMatchObject({ isDesired: true });
  });

  describe("limpieza de la captura y las suscripciones", () => {
    it("salir de la sala detiene la captura y suelta lo que se miraba", async () => {
      const { controller, room } = await connected();
      const ana = addRemote(room, "ana", { screen: true });
      controller.watch("ana");
      await controller.toggleScreenShare();
      const captured = [room.screen.video!, room.screen.audio!].map((p) => p.track!.mediaStreamTrack!);

      controller.leave();
      expect(captured.map((t) => t.readyState)).toEqual(["ended", "ended"]);
      expect(controller.getSnapshot()).toBeNull();
      expect(room.disconnect).toHaveBeenCalled();
      expect(ana.video!.setSubscribed).toHaveBeenCalledTimes(1); // solo la suscripción inicial al mirar
    });

    it("cambiar de canal detiene la captura de la sala anterior y la nueva empieza sin transmisiones", async () => {
      const { controller, rooms, room } = await connected();
      await controller.toggleScreenShare();
      const captured = room.screen.video!.track!.mediaStreamTrack!;

      await controller.join(B);
      expect(captured.readyState).toBe("ended");
      expect(controller.getSnapshot()).toMatchObject({ channelId: "cb", screenSharing: false, streams: [], watching: null });
      expect(rooms[1]!.screen.video).toBeUndefined();
    });

    it("una caída o expulsión detiene la captura y limpia las transmisiones", async () => {
      const { controller, room } = await connected();
      await controller.toggleScreenShare();
      const captured = room.screen.video!.track!.mediaStreamTrack!;

      room.emit(RoomEvent.Disconnected, DisconnectReason.PARTICIPANT_REMOVED);
      await vi.waitFor(() => expect(controller.getSnapshot()?.status).toBe("disconnected"));
      expect(captured.readyState).toBe("ended");
      expect(controller.getSnapshot()).toMatchObject({ screenSharing: false, streams: [], watching: null });
    });

    it("terminar la sesión desde fuera (canal borrado o expulsión) detiene la captura", async () => {
      const { controller, room } = await connected();
      await controller.toggleScreenShare();
      const captured = room.screen.video!.track!.mediaStreamTrack!;

      controller.terminate("El canal de voz se ha borrado.");
      await vi.waitFor(() => expect(captured.readyState).toBe("ended"));
      expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", screenSharing: false, streams: [] });
    });

    it("si se sale mientras el diálogo del navegador está abierto, la captura que llega tarde se detiene", async () => {
      const gate = deferred();
      const { controller, room } = await connected();
      const original = room.localParticipant.setScreenShareEnabled;
      room.localParticipant.setScreenShareEnabled = async (...args: [boolean, unknown?, unknown?]) => {
        if (args[0]) await gate.promise;
        return original(...args);
      };
      const sharing = controller.toggleScreenShare();
      await vi.waitFor(() => expect(controller.getSnapshot()?.screenPending).toBe(true));

      controller.leave();
      gate.resolve();
      await sharing;
      expect(room.screen.video).toBeUndefined();
    });

    it("no se puede compartir si la sala no está conectada", async () => {
      const gate = deferred();
      const { controller, rooms } = start((r) => {
        r.connectGate = gate;
      });
      const joining = controller.join(A);
      await vi.waitFor(() => expect(rooms).toHaveLength(1));
      await controller.toggleScreenShare();
      expect(rooms[0]!.screenCalls).toEqual([]);
      gate.resolve();
      await joining;
    });
  });
});

describe("VoiceController: moderación", () => {
  const MIC = 2;
  const SCREEN = 3;
  const SCREEN_AUDIO = 4;
  const connected = async (configure?: (room: FakeRoom) => void) => {
    const s = start((room) => configure?.(room));
    await s.controller.join(A);
    return { ...s, room: s.rooms[0]! };
  };
  const setPermissions = (room: FakeRoom, sources: number[]) => {
    const previous = room.localParticipant.permissions;
    room.localParticipant.permissions = { canPublish: true, canPublishSources: sources };
    room.emit(RoomEvent.ParticipantPermissionsChanged, previous, room.localParticipant);
  };

  it("un silencio de servidor en vivo deja el micro bloqueado, silenciado y sin intentar publicar", async () => {
    const { controller, room, api } = await connected();
    expect(room.micEnabled).toBe(true);

    setPermissions(room, [SCREEN, SCREEN_AUDIO]);
    await vi.waitFor(() => expect(room.micEnabled).toBe(false));
    expect(controller.getSnapshot()).toMatchObject({ micBlocked: true, muted: true, notice: expect.stringMatching(/moderador te ha silenciado/) });
    await vi.waitFor(() => expect(api.setMine).toHaveBeenLastCalledWith("s1", true, false));

    // Pulsar silenciar no intenta abrir el micrófono.
    room.micCalls.length = 0;
    controller.toggleMute();
    await vi.waitFor(() => expect(controller.getSnapshot()?.micBlocked).toBe(true));
    await Promise.resolve();
    expect(room.micCalls).toEqual([]);
    expect(room.micEnabled).toBe(false);
  });

  it("al quitar el silencio de servidor el micro se puede volver a activar sin reconectar", async () => {
    const { controller, room } = await connected();
    setPermissions(room, [SCREEN, SCREEN_AUDIO]);
    await vi.waitFor(() => expect(controller.getSnapshot()?.micBlocked).toBe(true));

    setPermissions(room, [MIC, SCREEN, SCREEN_AUDIO]);
    expect(controller.getSnapshot()).toMatchObject({ micBlocked: false, muted: true, notice: null });
    expect(room.micEnabled).toBe(false);
    controller.toggleMute();
    await vi.waitFor(() => expect(room.micEnabled).toBe(true));
    expect(controller.getSnapshot()).toMatchObject({ muted: false, micBlocked: false });
    expect(room.connects).toBe(1);
  });

  it("un token sin permiso de micrófono entra silenciado y no abre el micrófono", async () => {
    const { controller, room } = await connected((r) => {
      r.localParticipant.permissions = { canPublish: true, canPublishSources: [SCREEN, SCREEN_AUDIO] };
    });
    expect(controller.getSnapshot()).toMatchObject({ status: "connected", micBlocked: true, muted: true, listenOnly: false });
    expect(room.micCalls).not.toContain(true);
    expect(room.micEnabled).toBe(false);
  });

  it("los permisos ajenos o sin cambios relevantes no tocan nada", async () => {
    const { controller, room } = await connected();
    room.emit(RoomEvent.ParticipantPermissionsChanged, undefined, { identity: "otro" });
    room.localParticipant.permissions = { canPublish: true, canPublishSources: [MIC, SCREEN, SCREEN_AUDIO] };
    room.emit(RoomEvent.ParticipantPermissionsChanged, undefined, room.localParticipant);
    expect(controller.getSnapshot()).toMatchObject({ micBlocked: false, screenAllowed: true, muted: false });
  });

  it("si el servidor despublica la pantalla y quita el permiso, queda «no compartiendo», con aviso y sin poder compartir", async () => {
    const { controller, room } = await connected();
    await controller.toggleScreenShare();
    expect(controller.getSnapshot()?.screenSharing).toBe(true);
    const tracks = [room.screen.video!.track!.mediaStreamTrack!, room.screen.audio!.track!.mediaStreamTrack!];

    // LiveKit quita el permiso y despublica las pistas: la captura local se detiene y la interfaz lo refleja.
    setPermissions(room, [MIC]);
    await vi.waitFor(() => expect(controller.getSnapshot()?.screenSharing).toBe(false));
    expect(controller.getSnapshot()).toMatchObject({
      status: "connected", error: null, streams: [], screenAllowed: false, screenNotice: "Un moderador ha detenido tu pantalla compartida.",
    });
    expect(tracks.map((t) => t.readyState)).toEqual(["ended", "ended"]);

    room.screenCalls.length = 0;
    await controller.toggleScreenShare();
    expect(room.screenCalls).toEqual([]);
    expect(controller.getSnapshot()?.screenSharing).toBe(false);
  });

  it("si la pista se despublica antes que el permiso, el aviso sale igualmente", async () => {
    const { controller, room } = await connected();
    await controller.toggleScreenShare();
    endFromBrowser(room);
    await vi.waitFor(() => expect(controller.getSnapshot()?.screenSharing).toBe(false));
    expect(controller.getSnapshot()?.screenNotice).toBeNull();

    setPermissions(room, [MIC]);
    expect(controller.getSnapshot()).toMatchObject({ screenAllowed: false, screenNotice: expect.stringMatching(/moderador ha detenido/) });
  });

  it("dejar de compartir uno mismo no genera el aviso del moderador", async () => {
    const { controller } = await connected();
    await controller.toggleScreenShare();
    await controller.toggleScreenShare();
    expect(controller.getSnapshot()).toMatchObject({ screenSharing: false, screenAllowed: true, screenNotice: null });
  });

  it("si la pista se despublica con el permiso ya quitado, el aviso sale sin esperar al evento de permisos", async () => {
    const { controller, room } = await connected();
    await controller.toggleScreenShare();
    room.localParticipant.permissions = { canPublish: true, canPublishSources: [MIC] };
    endFromBrowser(room);
    await vi.waitFor(() => expect(controller.getSnapshot()?.screenSharing).toBe(false));
    expect(controller.getSnapshot()).toMatchObject({ screenAllowed: false, screenNotice: expect.stringMatching(/moderador ha detenido/), error: null });
  });

  it("una desconexión por un moderador informa y deja volver a entrar", async () => {
    const { controller, room } = await connected();
    room.emit(RoomEvent.Disconnected, DisconnectReason.PARTICIPANT_REMOVED);
    expect(controller.getSnapshot()).toMatchObject({ status: "disconnected", canRetry: true, error: expect.stringMatching(/moderador te ha desconectado/) });
  });
});

describe("VoiceController: push-to-talk", () => {
  const flush = () => new Promise<void>((resolve) => setTimeout(resolve, 0));
  const ptt = async (configure?: (room: FakeRoom) => void) => {
    const s = start((room) => configure?.(room));
    s.controller.setPushToTalk(true);
    await s.controller.join(A);
    await flush();
    return { ...s, room: s.rooms[0]! };
  };

  it("entra con el micrófono cerrado: no se abre hasta pulsar el atajo", async () => {
    const { controller, room } = await ptt();
    expect(room.micCalls).toEqual([]);
    expect(room.micEnabled).toBe(false);
    expect(controller.getSnapshot()).toMatchObject({ pushToTalk: true, transmitting: false, muted: false });
  });

  it("transmite mientras se mantiene el atajo y se silencia al soltarlo, sin avisar a la API del silencio", async () => {
    const { controller, room, api } = await ptt();
    controller.pushToTalk(true);
    await vi.waitFor(() => expect(controller.getSnapshot()?.transmitting).toBe(true));
    expect(room.micEnabled).toBe(true);
    controller.pushToTalk(false);
    await vi.waitFor(() => expect(controller.getSnapshot()?.transmitting).toBe(false));
    expect(room.micEnabled).toBe(false);
    expect(api.setMine).not.toHaveBeenCalled();
  });

  it("no transmite si estás silenciado o ensordecido", async () => {
    const { controller, room } = await ptt();
    controller.toggleMute();
    await vi.waitFor(() => expect(controller.getSnapshot()?.muted).toBe(true));
    controller.pushToTalk(true);
    await flush();
    expect(room.micEnabled).toBe(false);
    expect(controller.getSnapshot()?.transmitting).toBe(false);
    controller.pushToTalk(false);
    controller.toggleMute();
    await vi.waitFor(() => expect(controller.getSnapshot()?.muted).toBe(false));
    controller.toggleDeafen();
    await vi.waitFor(() => expect(controller.getSnapshot()?.deafened).toBe(true));
    controller.pushToTalk(true);
    await flush();
    expect(room.micEnabled).toBe(false);
  });

  it("no publica si un moderador te ha silenciado en el servidor", async () => {
    const { controller, room } = await ptt();
    const previous = room.localParticipant.permissions;
    room.localParticipant.permissions = { canPublish: true, canPublishSources: [3, 4] };
    room.emit(RoomEvent.ParticipantPermissionsChanged, previous, room.localParticipant);
    await vi.waitFor(() => expect(controller.getSnapshot()?.micBlocked).toBe(true));
    room.micCalls.length = 0;
    controller.pushToTalk(true);
    await flush();
    expect(room.micCalls).not.toContain(true);
    expect(room.micEnabled).toBe(false);
  });

  it("al perder la conexión con el atajo pulsado se silencia, y no vuelve a transmitir sin una pulsación nueva", async () => {
    const { controller, room } = await ptt();
    controller.pushToTalk(true);
    await vi.waitFor(() => expect(room.micEnabled).toBe(true));
    room.emit(RoomEvent.Reconnecting);
    await vi.waitFor(() => expect(room.micEnabled).toBe(false));
    expect(controller.getSnapshot()?.transmitting).toBe(false);
    room.emit(RoomEvent.Reconnected);
    await flush();
    expect(room.micEnabled).toBe(false);
    controller.pushToTalk(true);
    await vi.waitFor(() => expect(room.micEnabled).toBe(true));
  });

  it("una desconexión definitiva deja transmitting a false", async () => {
    const { controller, room } = await ptt();
    controller.pushToTalk(true);
    await vi.waitFor(() => expect(controller.getSnapshot()?.transmitting).toBe(true));
    room.emit(RoomEvent.Disconnected, DisconnectReason.SERVER_SHUTDOWN);
    await vi.waitFor(() => expect(controller.getSnapshot()?.status).toBe("disconnected"));
    expect(controller.getSnapshot()?.transmitting).toBe(false);
  });

  it("activarlo en plena llamada cierra el micrófono; desactivarlo lo devuelve a su estado normal", async () => {
    const { controller, rooms } = start();
    await controller.join(A);
    const live_ = rooms[0]!;
    expect(live_.micEnabled).toBe(true);
    controller.setPushToTalk(true);
    await vi.waitFor(() => expect(live_.micEnabled).toBe(false));
    controller.setPushToTalk(false);
    await vi.waitFor(() => expect(live_.micEnabled).toBe(true));
    expect(controller.getSnapshot()).toMatchObject({ pushToTalk: false, transmitting: false });
  });

  it("sin micrófono, al pulsar el atajo queda solo escuchando y avisado", async () => {
    const denied = Object.assign(new Error("x"), { name: "NotAllowedError" });
    const { controller, room, api } = await ptt((r) => {
      r.micEnableError = denied;
    });
    controller.pushToTalk(true);
    await vi.waitFor(() => expect(controller.getSnapshot()?.listenOnly).toBe(true));
    expect(room.micEnabled).toBe(false);
    expect(controller.getSnapshot()).toMatchObject({ muted: true, transmitting: false });
    await vi.waitFor(() => expect(api.setMine).toHaveBeenCalledWith("s1", true, false));
  });

  it("si no se puede silenciar al soltar, no se anuncia un silencio falso", async () => {
    const { controller, room } = await ptt();
    controller.pushToTalk(true);
    await vi.waitFor(() => expect(room.micEnabled).toBe(true));
    room.micDisableFails = true;
    controller.pushToTalk(false);
    await vi.waitFor(() => expect(controller.getSnapshot()?.notice).toMatch(/sigue activo/));
    expect(controller.getSnapshot()?.transmitting).toBe(true);
  });

  it("sin modo push-to-talk el atajo no hace nada", async () => {
    const { controller, rooms } = start();
    await controller.join(A);
    const room = rooms[0]!;
    room.micCalls.length = 0;
    controller.pushToTalk(true);
    await flush();
    expect(room.micCalls).toEqual([]);
    expect(room.micEnabled).toBe(true);
  });

  it("leave devuelve una promesa que se resuelve al cerrar la sala", async () => {
    const { controller, room } = await ptt();
    await controller.leave();
    expect(room.disconnect).toHaveBeenCalled();
  });
});
