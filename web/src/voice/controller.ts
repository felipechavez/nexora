import { LogLevel, Room, RoomEvent, Track, setLogLevel } from "livekit-client";
import type { Participant, RemoteParticipant, RemoteTrack, RemoteTrackPublication } from "livekit-client";
import { voiceApi } from "../api/client";
import { ApiError } from "../api/errors";
import { loadDevice, saveDevice, supportsOutputSelection, type DeviceKind } from "./devices";
import { CONNECT_FAILED_TEXT, disconnectText, joinErrorText, micErrorText } from "./messages";

export interface VoiceTarget {
  serverId: string;
  serverName: string;
  channelId: string;
  channelName: string;
}

export interface DeviceOption {
  deviceId: string;
  label: string;
}

export type VoiceStatus = "connecting" | "connected" | "reconnecting" | "disconnected";

/** Lo que la interfaz necesita saber de la sesión de voz propia. `null` en el controlador = no hay sesión. */
export interface VoiceSession extends VoiceTarget {
  status: VoiceStatus;
  /** Silencio pedido por el usuario. Al ensordecerse no cambia: es lo que se restaura al dejar de estarlo. */
  muted: boolean;
  deafened: boolean;
  /** Sin micrófono (permiso denegado o ausente): se oye pero no se habla. */
  listenOnly: boolean;
  /** El navegador bloqueó la reproducción automática: hace falta un gesto del usuario. */
  audioBlocked: boolean;
  notice: string | null;
  error: string | null;
  /** False si volver a entrar no tiene sentido (se perdió el acceso al servidor o al canal). */
  canRetry: boolean;
  /** userId de quienes hablan ahora mismo (incluido el propio). */
  speaking: readonly string[];
  inputs: readonly DeviceOption[];
  outputs: readonly DeviceOption[];
  inputId: string;
  outputId: string;
}

interface VoiceApi {
  token: typeof voiceApi.token;
  setMine: typeof voiceApi.setMine;
}

const SIGNAL_MAX_ATTEMPTS = 8;
const SIGNAL_FAILED_TEXT = "No se pudo avisar de tu estado de silencio a los demás. Tu micrófono sí está como lo ves aquí.";
const wait = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

// El token viaja en la URL de señalización: la librería no debe escribir nada en la consola.
setLogLevel(LogLevel.silent);

/**
 * Sesión de voz de la pestaña: una sola sala de LiveKit a la vez. Vive fuera de React; el proveedor
 * se suscribe con `subscribe`/`getSnapshot`. Nunca escribe el token ni la URL en la consola.
 */
export class VoiceController {
  private session: VoiceSession | null = null;
  private room: Room | null = null;
  private generation = 0;
  private deaf = false;
  private container: HTMLElement | null = null;
  private readonly audio = new Map<string, HTMLMediaElement>();
  private readonly listeners = new Set<() => void>();
  private queue: Promise<void> = Promise.resolve();
  private desired: { selfMute: boolean; selfDeaf: boolean } | null = null;
  private sending = false;

  constructor(
    private readonly api: VoiceApi = voiceApi,
    private readonly createRoom: () => Room = () => new Room(),
  ) {}

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = (): VoiceSession | null => this.session;

  /** Al cerrar la pestaña se avisa a LiveKit, para que el resto vea la salida enseguida. */
  private readonly onPageHide = () => {
    void this.room?.disconnect().catch(() => undefined);
  };

  attach(): void {
    window.addEventListener("pagehide", this.onPageHide);
  }

  /** Desmontaje (cierre de sesión): se sale de la sala y se limpia todo. */
  detach(): void {
    window.removeEventListener("pagehide", this.onPageHide);
    this.leave();
    this.container?.remove();
    this.container = null;
  }

  async join(target: VoiceTarget): Promise<void> {
    const current = this.session;
    if (current && current.channelId === target.channelId && current.status !== "disconnected") return;
    const generation = this.reset();
    const closing = this.closeRoom();
    // Cambiar de canal o volver a entrar conserva el silencio y el ensordecido, como en Discord.
    const muted = current?.muted ?? false;
    const deafened = current?.deafened ?? false;
    this.deaf = deafened;
    this.set({
      ...target, status: "connecting", muted, deafened, listenOnly: false, audioBlocked: false,
      notice: null, error: null, canRetry: true, speaking: [], inputs: [], outputs: [], inputId: "", outputId: "",
    });
    await closing;
    if (generation !== this.generation) return;

    let grant;
    try {
      grant = await this.api.token(target.serverId, target.channelId);
    } catch (error) {
      if (generation === this.generation) this.fail(joinErrorText(error), !(error instanceof ApiError && error.status === 404));
      return;
    }
    if (generation !== this.generation) return;

    const room = this.createRoom();
    this.room = room;
    this.wire(room);
    try {
      await room.connect(grant.url, grant.token);
    } catch {
      if (generation === this.generation && this.room === room) {
        this.room = null;
        room.removeAllListeners();
        void room.disconnect().catch(() => undefined);
        this.fail(CONNECT_FAILED_TEXT);
      }
      return;
    }
    if (generation !== this.generation) {
      // Mientras conectaba, el usuario eligió otro canal o salió: esta sala sobra.
      room.removeAllListeners();
      void room.disconnect().catch(() => undefined);
      return;
    }

    this.patch({ status: "connected", audioBlocked: !room.canPlaybackAudio });
    if (muted || deafened) this.pushSignal();
    else await this.enableMicrophone(room, generation);
    await this.applySavedDevices(room, generation);
    await this.refreshDevices(room, generation);
  }

  /** Salida pedida por el usuario (o por el ciclo de vida de la aplicación): no deja sesión. */
  leave(): void {
    this.reset();
    this.set(null);
    void this.closeRoom();
  }

  /** La sesión termina por algo ajeno al usuario (pierde el servidor o el canal): queda el aviso. */
  terminate(reason: string): void {
    const session = this.session;
    if (!session || (session.status === "disconnected" && !session.canRetry)) return;
    this.reset();
    void this.closeRoom();
    this.patch({ status: "disconnected", error: reason, notice: null, canRetry: false, speaking: [], audioBlocked: false });
  }

  /** Mantiene al día los nombres mostrados si el canal o el servidor se renombran durante la llamada. */
  updateNames(names: { serverId: string; serverName?: string; channelId?: string; channelName?: string }): void {
    const s = this.session;
    if (!s || s.serverId !== names.serverId) return;
    const serverName = names.serverName ?? s.serverName;
    const channelName = names.channelId === s.channelId && names.channelName ? names.channelName : s.channelName;
    if (serverName !== s.serverName || channelName !== s.channelName) this.patch({ serverName, channelName });
  }

  retry(): void {
    const session = this.session;
    if (!session || session.status !== "disconnected" || !session.canRetry) return;
    const { serverId, serverName, channelId, channelName } = session;
    void this.join({ serverId, serverName, channelId, channelName });
  }

  toggleMute(): void {
    this.enqueue(async () => {
      const s = this.session;
      if (!s || s.status === "disconnected" || !this.room) return;
      // Como en Discord: pulsar silenciar estando ensordecido quita las dos cosas.
      if (s.deafened) await this.applyLocal(false, false);
      else await this.applyLocal(!s.muted, false);
    });
  }

  toggleDeafen(): void {
    this.enqueue(async () => {
      const s = this.session;
      if (!s || s.status === "disconnected" || !this.room) return;
      await this.applyLocal(s.muted, !s.deafened);
    });
  }

  async startAudio(): Promise<void> {
    const room = this.room;
    if (!room) return;
    try {
      await room.startAudio();
    } catch {
      // Se reflejará en audioBlocked.
    }
    if (this.room === room) this.patch({ audioBlocked: !room.canPlaybackAudio });
  }

  async setDevice(kind: DeviceKind, deviceId: string): Promise<void> {
    const room = this.room;
    if (!room) return;
    try {
      if (!(await room.switchActiveDevice(kind, deviceId, true))) throw new Error("rechazado");
      saveDevice(kind, deviceId);
      this.patch(kind === "audioinput" ? { inputId: deviceId } : { outputId: deviceId });
    } catch {
      if (this.room === room) this.patch({ notice: "No se pudo usar ese dispositivo. Se mantiene el anterior." });
    }
  }

  // ---- interno ----

  private set(next: VoiceSession | null): void {
    this.session = next;
    for (const listener of [...this.listeners]) listener();
  }

  private patch(changes: Partial<VoiceSession>): void {
    if (this.session) this.set({ ...this.session, ...changes });
  }

  /** Invalida lo que haya en vuelo (entradas, avisos de estado) y devuelve la nueva generación. */
  private reset(): number {
    this.desired = null;
    this.deaf = false;
    return ++this.generation;
  }

  private fail(error: string, canRetry = true): void {
    this.patch({ status: "disconnected", error, notice: null, canRetry, speaking: [], audioBlocked: false });
  }

  private enqueue(task: () => Promise<void>): void {
    this.queue = this.queue.then(task).catch(() => undefined);
  }

  private async closeRoom(): Promise<void> {
    const room = this.room;
    this.room = null;
    this.audio.clear();
    this.container?.replaceChildren();
    if (!room) return;
    room.removeAllListeners();
    await room.disconnect().catch(() => undefined);
  }

  private ensureContainer(): HTMLElement {
    if (!this.container) {
      const element = document.createElement("div");
      element.hidden = true;
      element.dataset.voiceAudio = "";
      document.body.appendChild(element);
      this.container = element;
    }
    return this.container;
  }

  private wire(room: Room): void {
    const live = () => this.room === room;
    room
      .on(RoomEvent.Reconnecting, () => {
        if (live()) this.patch({ status: "reconnecting" });
      })
      .on(RoomEvent.Reconnected, () => {
        if (live()) this.patch({ status: "connected", audioBlocked: !room.canPlaybackAudio });
      })
      .on(RoomEvent.Disconnected, (reason) => {
        if (!live()) return;
        // Caída definitiva (red, expulsión, sala borrada): no se reconecta en bucle, se informa y se ofrece volver a entrar.
        this.reset();
        void this.closeRoom();
        this.fail(disconnectText(reason));
      })
      .on(RoomEvent.TrackSubscribed, (track: RemoteTrack, publication: RemoteTrackPublication, participant: RemoteParticipant) => {
        if (!live() || track.kind !== Track.Kind.Audio) return;
        const element = track.attach();
        element.muted = this.deaf;
        element.dataset.participantId = participant.identity;
        this.ensureContainer().appendChild(element);
        this.audio.set(track.sid ?? publication.trackSid, element);
      })
      .on(RoomEvent.TrackUnsubscribed, (track: RemoteTrack, publication: RemoteTrackPublication) => {
        for (const element of track.detach()) element.remove();
        this.audio.delete(track.sid ?? publication.trackSid);
      })
      .on(RoomEvent.AudioPlaybackStatusChanged, () => {
        if (live()) this.patch({ audioBlocked: !room.canPlaybackAudio });
      })
      .on(RoomEvent.ActiveSpeakersChanged, (speakers: Participant[]) => {
        if (live()) this.patch({ speaking: speakers.map((s) => s.identity) });
      })
      .on(RoomEvent.MediaDevicesChanged, () => {
        if (live()) void this.refreshDevices(room, this.generation);
      })
      .on(RoomEvent.MediaDevicesError, (error: Error) => {
        if (live()) this.patch({ notice: micErrorText(error) });
      });
  }

  private setRemoteMuted(deafened: boolean): void {
    this.deaf = deafened;
    for (const element of this.audio.values()) element.muted = deafened;
  }

  private async enableMicrophone(room: Room, generation: number): Promise<void> {
    try {
      await room.localParticipant.setMicrophoneEnabled(true);
    } catch (error) {
      if (generation !== this.generation) return;
      // Decisión: sin micrófono se entra igualmente, solo escuchando, y se avisa a los demás de que estás silenciado.
      this.patch({ listenOnly: true, muted: true, notice: micErrorText(error) });
      this.pushSignal();
    }
  }

  /** Cambia el silencio y el ensordecido: primero la pista local (manda), después la señal visible para los demás. */
  private async applyLocal(muted: boolean, deafened: boolean): Promise<void> {
    const room = this.room;
    const generation = this.generation;
    const previous = this.session;
    if (!room || !previous) return;
    const micOn = !muted && !deafened;
    let listenOnly = previous.listenOnly;
    let notice: string | null = previous.notice;
    // Ensordecer es inmediato: el audio remoto se corta antes de esperar al micrófono.
    this.setRemoteMuted(deafened);
    if (deafened !== previous.deafened) this.patch({ deafened });
    try {
      await room.localParticipant.setMicrophoneEnabled(micOn);
      if (micOn) {
        listenOnly = false;
        notice = null;
      }
    } catch (error) {
      if (generation !== this.generation) return;
      if (micOn) {
        // No se pudo (re)abrir el micrófono: se queda en silencio y solo escuchando.
        listenOnly = true;
        muted = true;
        notice = micErrorText(error);
      } else if (room.localParticipant.isMicrophoneEnabled) {
        // No se pudo cortar la pista y sigue emitiendo: no se anuncia un silencio que no es verdad
        // (la API trata ensordecer como silenciar), así que se deshace el cambio entero.
        muted = false;
        deafened = false;
        this.setRemoteMuted(false);
        notice = "No se pudo silenciar el micrófono: sigue activo. Desconéctate si necesitas dejar de transmitir.";
      }
    }
    if (generation !== this.generation) return;
    this.patch({ muted, deafened, listenOnly, notice });
    this.pushSignal();
  }

  /**
   * Avisa a la API del estado visible. Solo manda el último valor deseado; si la API aún no sabe que
   * estamos en la sala (el webhook puede tardar: 409) o hay límite (429), reintenta con espera.
   */
  private pushSignal(): void {
    const s = this.session;
    if (!s) return;
    this.desired = { selfMute: s.muted || s.deafened, selfDeaf: s.deafened };
    if (!this.sending) void this.flushSignal();
  }

  private async flushSignal(): Promise<void> {
    this.sending = true;
    const generation = this.generation;
    let attempts = 0;
    try {
      while (this.desired && generation === this.generation) {
        const want = this.desired;
        const serverId = this.session?.serverId;
        if (!serverId || this.session?.status === "disconnected") return;
        try {
          await this.api.setMine(serverId, want.selfMute, want.selfDeaf);
          attempts = 0;
          if (this.desired === want) {
            this.desired = null;
            if (generation === this.generation && this.session?.notice === SIGNAL_FAILED_TEXT) this.patch({ notice: null });
          }
        } catch (error) {
          attempts++;
          if (attempts >= SIGNAL_MAX_ATTEMPTS) {
            if (generation === this.generation) this.patch({ notice: SIGNAL_FAILED_TEXT });
            this.desired = null;
            return;
          }
          const status = error instanceof ApiError ? error.status : 0;
          await wait(status === 429 ? 5000 : status === 409 ? Math.min(500 * attempts, 2000) : 1500);
        }
      }
    } finally {
      this.sending = false;
      // Si la sesión cambió mientras esperaba, el aviso de la nueva sesión no tuvo quién lo enviara.
      if (this.desired && generation !== this.generation) void this.flushSignal();
    }
  }

  private async applySavedDevices(room: Room, generation: number): Promise<void> {
    const kinds: DeviceKind[] = supportsOutputSelection() ? ["audioinput", "audiooutput"] : ["audioinput"];
    for (const kind of kinds) {
      const saved = loadDevice(kind);
      if (!saved || generation !== this.generation) continue;
      try {
        if (!(await room.switchActiveDevice(kind, saved, true))) saveDevice(kind, null);
      } catch {
        // El dispositivo recordado ya no existe: se vuelve al predeterminado.
        saveDevice(kind, null);
      }
    }
  }

  private async refreshDevices(room: Room, generation: number): Promise<void> {
    try {
      const [ins, outs] = await Promise.all([
        Room.getLocalDevices("audioinput", false),
        supportsOutputSelection() ? Room.getLocalDevices("audiooutput", false) : Promise.resolve([]),
      ]);
      if (generation !== this.generation || this.room !== room) return;
      const options = (list: MediaDeviceInfo[], fallback: string): DeviceOption[] =>
        list.filter((d) => d.deviceId).map((d, i) => ({ deviceId: d.deviceId, label: d.label || `${fallback} ${i + 1}` }));
      this.patch({
        inputs: options(ins, "Micrófono"),
        outputs: options(outs, "Altavoz"),
        inputId: room.getActiveDevice("audioinput") ?? "",
        outputId: room.getActiveDevice("audiooutput") ?? "",
      });
    } catch {
      // Sin lista de dispositivos: el panel solo muestra los controles básicos.
    }
  }
}
