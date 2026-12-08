import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, useSyncExternalStore, type ReactNode } from "react";
import { voiceApi } from "../api/client";
import { installUpdate, onInstallUpdateRequested, onPushToTalk, onQuitRequested, onTrayToggleMute, quitApp, setTrayMuteState } from "../desktop";
import { desktopSettings, useDesktopSettings } from "../desktop/settingsStore";
import type { Server } from "../api/types";
import { useRealtimeEvent } from "../realtime/RealtimeContext";
import { VoiceController, type VoiceSession, type VoiceTarget } from "./controller";
import { PasswordDialog } from "./PasswordDialog";
import type { DeviceKind } from "./devices";
import {
  applyVoiceSnapshot, applyVoiceState, emptyVoiceStates, removeVoiceChannel, type VoiceStates,
} from "./state";

interface VoiceValue {
  /** Quién hay en cada canal de voz, de todos los servidores que se han cargado. */
  states: VoiceStates;
  session: VoiceSession | null;
  /** Carga `GET /voice` de un servidor (se aplica con la regla de versiones). */
  loadServer: (serverId: string) => void;
  join: (target: VoiceTarget) => void;
  leave: () => void;
  retry: () => void;
  /** Reintroducir la contraseña del canal cifrado de la sesión (vuelve a entrar con la nueva). */
  changePassword: () => void;
  toggleMute: () => void;
  toggleDeafen: () => void;
  /** Empieza o termina de compartir pantalla. */
  toggleScreenShare: () => void;
  /** Elige qué transmisión se ve en grande (null = ninguna). */
  watch: (userId: string | null) => void;
  /** Pinta una transmisión en un <video>; devuelve la función que lo suelta. */
  attachVideo: (userId: string, element: HTMLVideoElement) => () => void;
  /** Vista de transmisiones abierta (solo con la llamada activa). Si no, el área principal es el chat. */
  stageOpen: boolean;
  openStage: () => void;
  closeStage: () => void;
  /** Botón «Ver» del listado: entra al canal si hace falta, abre la vista de transmisiones y elige esa transmisión. */
  watchFrom: (target: VoiceTarget, userId: string) => void;
  startAudio: () => void;
  setDevice: (kind: DeviceKind, deviceId: string) => void;
  /** Sale de la sala con limpieza (sin esperar más de 2 s). Para hacerlo antes de reiniciar la aplicación al actualizar. */
  leaveForUpdate: () => Promise<void>;
  /** Actualiza el nombre mostrado del canal o servidor de la llamada si se renombran. */
  updateNames: (names: { serverId: string; serverName?: string; channelId?: string; channelName?: string }) => void;
}

const VoiceContext = createContext<VoiceValue | null>(null);

const wait = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));
const LOST_SERVER_TEXT = "Has perdido el acceso a este servidor, así que se ha cerrado la voz.";
const DELETED_CHANNEL_TEXT = "El canal de voz se ha borrado.";

/**
 * Estado de voz de la aplicación autenticada. Vive en la carcasa para que la llamada siga al cambiar de
 * servidor o de página, y al desmontarse (cierre de sesión) sale de la sala.
 * `loaded` indica que `servers` es la lista real (no un fallo de carga): solo entonces su ausencia significa expulsión.
 */
export function VoiceProvider({ servers, loaded, children }: { servers: Server[]; loaded: boolean; children: ReactNode }) {
  const [controller] = useState(() => new VoiceController());
  const session = useSyncExternalStore(controller.subscribe, controller.getSnapshot);
  const [states, setStates] = useState<VoiceStates>(emptyVoiceStates);
  const [stageRequested, setStageRequested] = useState(false);
  // Entrada pendiente de la contraseña de un canal cifrado. No contiene la contraseña: solo qué se quería abrir.
  const [prompt, setPrompt] = useState<{ target: VoiceTarget; watch?: string; changing: boolean } | null>(null);
  // Aunque se pidiera, la vista solo existe mientras haya una llamada activa.
  const stageOpen = stageRequested && !!session && session.status !== "disconnected";
  // Servidores con una carga en vuelo; `true` = llegó otra petición mientras tanto y hay que repetirla al terminar.
  const inFlight = useRef(new Map<string, boolean>());

  useEffect(() => {
    controller.attach();
    return () => controller.detach();
  }, [controller]);

  // Escritorio (no-op en el navegador): ajustes, push-to-talk global y menú de la bandeja.
  const desktop = useDesktopSettings();
  // Solo con el atajo realmente registrado: si otra aplicación lo tiene, el micrófono sigue funcionando con normalidad.
  const pushToTalk = !!desktop?.pttEnabled && desktop.pttActive;
  useEffect(() => {
    void desktopSettings.load();
  }, []);
  useEffect(() => controller.setPushToTalk(pushToTalk), [controller, pushToTalk]);
  useEffect(() => onPushToTalk((pressed) => controller.pushToTalk(pressed)), [controller]);
  useEffect(() => onTrayToggleMute(() => controller.toggleMute()), [controller]);
  useEffect(
    () =>
      onQuitRequested(() => {
        // Se sale de la sala con limpieza (el resto ve la salida) y después se cierra; sin respuesta en 2 s, se cierra igualmente.
        void Promise.race([controller.leave(), wait(2000)])
          .catch(() => undefined)
          .finally(() => void quitApp());
      }),
    [controller],
  );
  const leaveForUpdate = useCallback(
    () => Promise.race([controller.leave(), wait(2000)]).catch(() => undefined),
    [controller],
  );
  // «Actualizar y reiniciar» del menú de la bandeja: igual que «Salir», pero instalando en lugar de cerrar.
  useEffect(
    () => onInstallUpdateRequested(() => void leaveForUpdate().then(() => installUpdate()).catch(() => undefined)),
    [leaveForUpdate],
  );
  const inCall = !!session && session.status !== "disconnected";
  const mutedForTray = !!session && (session.muted || session.deafened);
  useEffect(() => {
    setTrayMuteState({ inCall, muted: mutedForTray });
  }, [inCall, mutedForTray]);
  useEffect(() => () => setTrayMuteState({ inCall: false, muted: false }), []);

  const loadServer = useCallback((serverId: string) => {
    const run = () => {
      inFlight.current.set(serverId, false);
      voiceApi.state(serverId).then(
        (items) => setStates((previous) => applyVoiceSnapshot(previous, serverId, items)),
        () => undefined, // Se reintenta con el siguiente Ready o al abrir el servidor.
      ).finally(() => {
        const again = inFlight.current.get(serverId);
        inFlight.current.delete(serverId);
        if (again) run();
      });
    };
    if (inFlight.current.has(serverId)) inFlight.current.set(serverId, true);
    else run();
  }, []);

  useRealtimeEvent("VoiceStateChanged", (event) => setStates((previous) => applyVoiceState(previous, event)));
  // Tras cada Ready (también al reconectar) se vuelve a cargar el estado: pudieron perderse eventos.
  useRealtimeEvent("Ready", ({ serverIds }) => serverIds.forEach(loadServer));
  useRealtimeEvent("ChannelDeleted", ({ channelId }) => {
    setStates((previous) => removeVoiceChannel(previous, channelId));
    if (controller.getSnapshot()?.channelId === channelId) controller.terminate(DELETED_CHANNEL_TEXT);
  });

  // Un administrador cambió el cifrado del canal de la llamada: el servidor cierra la sala y hay que volver a entrar.
  useRealtimeEvent("ChannelUpdated", ({ channel }) => controller.updateChannelMode(channel.id, channel.e2ee === true));

  // Expulsión, abandono o borrado del servidor: la lista de servidores deja de incluirlo.
  const sessionServerId = session?.serverId;
  useEffect(() => {
    if (loaded && sessionServerId && !servers.some((s) => s.id === sessionServerId)) controller.terminate(LOST_SERVER_TEXT);
  }, [controller, loaded, servers, sessionServerId]);

  // Renombrar el servidor durante la llamada se refleja en el panel.
  useEffect(() => {
    const server = servers.find((s) => s.id === sessionServerId);
    if (sessionServerId && server) controller.updateNames({ serverId: sessionServerId, serverName: server.name });
  }, [controller, servers, sessionServerId]);

  const value = useMemo<VoiceValue>(
    () => ({
      states,
      session,
      loadServer,
      join: (target) => {
        setStageRequested(false);
        if (target.e2ee && !controller.hasPassword(target.channelId)) setPrompt({ target, changing: false });
        else void controller.join(target);
      },
      leave: () => {
        setStageRequested(false);
        setPrompt(null);
        controller.leave();
      },
      retry: () => {
        setStageRequested(false);
        const current = controller.getSnapshot();
        if (current?.e2ee && !controller.hasPassword(current.channelId)) {
          const { serverId, serverName, channelId, channelName, e2ee } = current;
          setPrompt({ target: { serverId, serverName, channelId, channelName, e2ee }, changing: false });
        } else controller.retry();
      },
      changePassword: () => {
        const current = controller.getSnapshot();
        if (!current?.e2ee) return;
        const { serverId, serverName, channelId, channelName, e2ee } = current;
        setPrompt({ target: { serverId, serverName, channelId, channelName, e2ee }, changing: true });
      },
      toggleMute: () => controller.toggleMute(),
      toggleDeafen: () => controller.toggleDeafen(),
      toggleScreenShare: () => void controller.toggleScreenShare(),
      watch: (userId) => controller.watch(userId),
      attachVideo: controller.attachVideo,
      stageOpen,
      openStage: () => setStageRequested(true),
      closeStage: () => setStageRequested(false),
      watchFrom: (target, userId) => {
        setStageRequested(true);
        const current = controller.getSnapshot();
        if (current && current.channelId === target.channelId && current.status !== "disconnected") controller.watch(userId);
        else if (target.e2ee && !controller.hasPassword(target.channelId)) setPrompt({ target, watch: userId, changing: false });
        else void controller.join(target, userId);
      },
      startAudio: () => void controller.startAudio(),
      setDevice: (kind, deviceId) => void controller.setDevice(kind, deviceId),
      leaveForUpdate,
      updateNames: (names) => controller.updateNames(names),
    }),
    [controller, states, session, loadServer, stageOpen, leaveForUpdate],
  );

  return (
    <VoiceContext value={value}>
      {children}
      {prompt && (
        <PasswordDialog
          channelName={prompt.target.channelName}
          changing={prompt.changing}
          onClose={() => setPrompt(null)}
          onSubmit={(password) => {
            const { target, watch } = prompt;
            setPrompt(null);
            void controller.join(target, watch, password);
          }}
        />
      )}
    </VoiceContext>
  );
}

// eslint-disable-next-line react-refresh/only-export-components
export function useVoice(): VoiceValue {
  const value = useContext(VoiceContext);
  if (!value) throw new Error("useVoice debe usarse dentro de VoiceProvider.");
  return value;
}
