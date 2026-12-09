import { useCallback, useEffect, useLayoutEffect, useMemo, useReducer, useRef, useState } from "react";
import { messagesApi } from "../api/client";
import type { Member, Message } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { Alert } from "../components/Alert";
import { ConfirmDialog } from "../components/Dialogs";
import { errorText } from "../hooks";
import { useRealtime, useRealtimeEvent } from "../realtime/RealtimeContext";
import { Composer, type ComposerHandle, type Outgoing } from "./Composer";
import { buildRows } from "./format";
import { useDocumentVisible, useTypingLabel } from "./hooks";
import { MessageItem } from "./MessageItem";
import { compareIds, emptyList, findSentCopy, listReducer } from "./messages";
import { isUncertain, sendErrorText } from "./sendError";
import { useUnread } from "./UnreadContext";

interface Pending extends Outgoing {
  localId: string;
  /** Último mensaje que se conocía al enviar: lo que aparezca después puede ser este envío. */
  afterId: string | null;
  status: "sending" | "failed";
  error?: string;
  /** El fallo fue de red: el mensaje pudo llegar al servidor aunque no volviera la respuesta. */
  uncertain?: boolean;
}

interface Props {
  serverId: string;
  channel: { id: string; name: string };
  members: Member[];
  /** Admin o propietario: puede borrar mensajes ajenos. */
  canModerate: boolean;
}

const BOTTOM_THRESHOLD_PX = 48;
const TOP_THRESHOLD_PX = 120;
const MARK_READ_DELAY_MS = 600;
const MAX_RETRY_LOOKUP_PAGES = 3;
/** Sugerencias del canal vacío: rellenan el compositor, no envían nada. */
const SUGGESTIONS = ["¡Hola a todos!", "Presentaos aquí", "Normas del servidor"];

export function ChatChannel({ serverId, channel, members, canModerate }: Props) {
  const { user } = useAuth();
  const userId = user?.id ?? "";
  const { ready } = useRealtime();
  const { setViewing, markRead } = useUnread();
  const visible = useDocumentVisible();
  const typingLabel = useTypingLabel(serverId, channel.id);

  const [list, dispatch] = useReducer(listReducer, emptyList);
  const [phase, setPhase] = useState<"loading" | "ready" | "error">("loading");
  const [loadError, setLoadError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [olderError, setOlderError] = useState<string | null>(null);
  const [pending, setPending] = useState<Pending[]>([]);
  const [deleting, setDeleting] = useState<Message | null>(null);
  const [atBottom, setAtBottom] = useState(true);
  const [newBelow, setNewBelow] = useState(false);

  const scroller = useRef<HTMLDivElement>(null);
  const composer = useRef<ComposerHandle>(null);
  const atBottomRef = useRef(true);
  const restore = useRef<{ height: number; top: number } | null>(null);
  const forceBottom = useRef(false);
  const lastIdRef = useRef<string | null>(null);
  const loadingOlderRef = useRef(false);
  const lastMarked = useRef<string | null>(null);
  const sequence = useRef(0);

  // Historial: solo cuando la API ya envió Ready (así no se pierde ningún evento) y tras cada reconexión.
  useEffect(() => {
    if (!ready) return;
    let active = true;
    messagesApi.list(serverId, channel.id).then(
      (page) => {
        if (!active) return;
        dispatch({ type: "latest", page });
        setPhase("ready");
        setLoadError(null);
      },
      (error: unknown) => {
        if (!active) return;
        setPhase((current) => (current === "ready" ? current : "error"));
        setLoadError(errorText(error));
      },
    );
    return () => {
      active = false;
    };
  }, [ready, serverId, channel.id, attempt]);

  useRealtimeEvent("MessageCreated", (e) => {
    if (e.serverId !== serverId || e.message.channelId !== channel.id) return;
    dispatch({ type: "created", message: e.message });
    if (!atBottomRef.current && e.message.author.id !== userId) setNewBelow(true);
  });
  useRealtimeEvent("MessageUpdated", (e) => {
    if (e.serverId === serverId && e.message.channelId === channel.id) dispatch({ type: "updated", message: e.message });
  });
  useRealtimeEvent("UserUpdated", (e) => dispatch({ type: "renamed", userId: e.userId, displayName: e.displayName }));
  useRealtimeEvent("MessageDeleted", (e) => {
    if (e.serverId === serverId && e.channelId === channel.id) dispatch({ type: "deleted", messageId: e.messageId });
  });

  const scrollToBottom = useCallback(() => {
    const el = scroller.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, []);

  // Posición del scroll: al anteponer historial se conserva la vista; al llegar uno nuevo solo se baja si ya se estaba abajo.
  useLayoutEffect(() => {
    const el = scroller.current;
    if (!el) return;
    if (restore.current) {
      el.scrollTop = el.scrollHeight - restore.current.height + restore.current.top;
      restore.current = null;
      return;
    }
    const last = list.items.at(-1)?.id ?? null;
    const previous = lastIdRef.current;
    lastIdRef.current = last;
    if (last === previous) return;
    if (previous === null || atBottomRef.current || forceBottom.current) {
      el.scrollTop = el.scrollHeight;
      forceBottom.current = false;
    }
  }, [list.items]);

  // Un mensaje en envío ocupa sitio al final: si se estaba abajo (o es propio), se sigue abajo.
  useLayoutEffect(() => {
    if (atBottomRef.current || forceBottom.current) scrollToBottom();
  }, [pending.length, scrollToBottom]);

  const loadOlder = useCallback(async () => {
    const oldest = list.items[0];
    if (loadingOlderRef.current || !list.hasMore || !oldest) return;
    loadingOlderRef.current = true;
    setLoadingOlder(true);
    setOlderError(null);
    try {
      const page = await messagesApi.list(serverId, channel.id, oldest.id);
      const el = scroller.current;
      restore.current = el ? { height: el.scrollHeight, top: el.scrollTop } : null;
      dispatch({ type: "older", page });
    } catch (error) {
      // Con el chat ya cargado, el fallo se muestra junto al historial en vez de pasar desapercibido.
      setOlderError(errorText(error));
    } finally {
      loadingOlderRef.current = false;
      setLoadingOlder(false);
    }
  }, [list.items, list.hasMore, serverId, channel.id]);

  // Si el primer lote no llena la pantalla no habrá scroll que lo dispare: se pide el siguiente.
  useEffect(() => {
    const el = scroller.current;
    if (phase === "ready" && list.hasMore && el && el.scrollHeight <= el.clientHeight + 1) void loadOlder();
  }, [phase, list, loadOlder]);

  function onScroll() {
    const el = scroller.current;
    if (!el) return;
    const bottom = el.scrollHeight - el.scrollTop - el.clientHeight < BOTTOM_THRESHOLD_PX;
    atBottomRef.current = bottom;
    setAtBottom(bottom);
    if (bottom) setNewBelow(false);
    if (el.scrollTop < TOP_THRESHOLD_PX) void loadOlder();
  }

  // Lectura: con la pestaña visible, abajo del todo, se marca el último mensaje (sin retroceder).
  const lastId = list.items.at(-1)?.id ?? null;
  useEffect(() => {
    setViewing(visible ? { serverId, channelId: channel.id } : null);
    return () => setViewing(null);
  }, [visible, serverId, channel.id, setViewing]);
  useEffect(() => {
    if (!visible || !atBottom || !lastId || phase !== "ready") return;
    if (lastMarked.current && compareIds(lastId, lastMarked.current) <= 0) return;
    const timer = setTimeout(() => {
      lastMarked.current = lastId;
      markRead(serverId, channel.id, lastId);
    }, MARK_READ_DELAY_MS);
    return () => clearTimeout(timer);
  }, [visible, atBottom, lastId, phase, serverId, channel.id, markRead]);

  const post = useCallback(async (entry: Pending) => {
    setPending((current) => current.map((p) => (p.localId === entry.localId ? { ...p, status: "sending", error: undefined } : p)));
    try {
      const message = await messagesApi.create(serverId, channel.id, entry.content, entry.attachmentIds);
      forceBottom.current = true;
      dispatch({ type: "created", message });
      setPending((current) => current.filter((p) => p.localId !== entry.localId));
    } catch (error) {
      forceBottom.current = false;
      const uncertain = isUncertain(error);
      setPending((current) =>
        current.map((p) => (p.localId === entry.localId ? { ...p, status: "failed", error: sendErrorText(error), uncertain } : p)),
      );
    }
  }, [serverId, channel.id]);

  function submit(outgoing: Outgoing) {
    const entry: Pending = { ...outgoing, localId: `local-${++sequence.current}`, afterId: lastIdRef.current, status: "sending" };
    setPending((current) => [...current, entry]);
    forceBottom.current = true;
    void post(entry);
  }

  async function retry(entry: Pending) {
    if (entry.uncertain) {
      // Si el envío anterior sí llegó, se recupera en vez de duplicarlo. Se mira el historial posterior al último id conocido.
      try {
        let before: string | undefined;
        for (let pageNumber = 0; pageNumber < MAX_RETRY_LOOKUP_PAGES; pageNumber++) {
          const page = await messagesApi.list(serverId, channel.id, before, 100);
          if (pageNumber === 0) dispatch({ type: "latest", page });
          if (findSentCopy(page.items, userId, entry.content, entry.afterId)) {
            setPending((current) => current.filter((p) => p.localId !== entry.localId));
            return;
          }
          const oldest = page.items.at(-1);
          // Para en cuanto la página llega al último id conocido, o si no hay más.
          if (!page.hasMore || !oldest || entry.afterId === null || compareIds(oldest.id, entry.afterId) <= 0) break;
          before = oldest.id;
        }
      } catch {
        // Sin respuesta: se reintenta el envío igualmente.
      }
    }
    void post(entry);
  }

  const rows = useMemo(() => buildRows(list.items), [list.items]);

  return (
    <section className="chat" aria-label={`Chat de ${channel.name}`}>
      <div className="chat-log">
        <div
          ref={scroller}
          className="messages"
          role="log"
          aria-live="polite"
          aria-relevant="additions"
          aria-label="Mensajes"
          tabIndex={0}
          onScroll={onScroll}
        >
          {phase === "loading" && <p className="muted center" role="status">{ready ? "Cargando mensajes…" : "Conectando…"}</p>}
          {phase === "error" && (
            <div className="center">
              <Alert message={loadError} />
              <button type="button" className="secondary" onClick={() => { setPhase("loading"); setAttempt((n) => n + 1); }}>Reintentar</button>
            </div>
          )}
          {olderError && (
            <div className="center">
              <Alert message={`No se pudieron cargar los mensajes anteriores. ${olderError}`} />
              <button type="button" className="secondary" onClick={() => void loadOlder()}>Reintentar</button>
            </div>
          )}
          {loadingOlder && <p className="muted center" role="status">Cargando mensajes anteriores…</p>}
          {phase === "ready" && !list.hasMore && (list.items.length > 0 || pending.length > 0) && <p className="chat-start">Principio de #{channel.name}</p>}
          {phase === "ready" && !list.hasMore && list.items.length === 0 && pending.length === 0 && (
            <div className="channel-empty">
              <span className="channel-empty-mark" aria-hidden="true">#</span>
              <h3 className="channel-empty-title">Aquí empieza #{channel.name}</h3>
              <p className="channel-empty-text">Un canal limpio. Rompe el hielo y marca el tono de la conversación.</p>
              <div className="channel-empty-actions">
                {SUGGESTIONS.map((label) => (
                  <button key={label} type="button" className="suggestion ghost" onClick={() => composer.current?.fill(label)}>{label}</button>
                ))}
              </div>
            </div>
          )}
          <ul>
            {rows.map((row) =>
              row.kind === "day" ? (
                <li key={row.key} className="day-separator"><span>{row.label}</span></li>
              ) : (
                <MessageItem
                  key={row.key}
                  serverId={serverId}
                  message={row.message}
                  grouped={row.grouped}
                  members={members}
                  userId={userId}
                  canModerate={canModerate}
                  onEdit={async (message, content) => {
                    const updated = await messagesApi.edit(serverId, channel.id, message.id, content);
                    dispatch({ type: "updated", message: updated });
                  }}
                  onDelete={setDeleting}
                  onMediaLoad={() => atBottomRef.current && scrollToBottom()}
                />
              ),
            )}
            {pending.map((p) => (
              <li key={p.localId} className={`message pending${p.status === "failed" ? " failed" : ""}`}>
                <p className="message-text">{p.content}</p>
                {p.fileNames.length > 0 && <p className="muted">Adjuntos: {p.fileNames.join(", ")}</p>}
                {p.status === "sending" ? (
                  <span className="muted" role="status">Enviando…</span>
                ) : (
                  <span className="pending-actions">
                    <span className="field-error" role="alert">{p.error}</span>
                    <button type="button" className="icon" onClick={() => void retry(p)}>Reintentar</button>
                    <button type="button" className="icon" onClick={() => setPending((c) => c.filter((x) => x.localId !== p.localId))}>Descartar</button>
                  </span>
                )}
              </li>
            ))}
          </ul>
        </div>
        {newBelow && (
          <button type="button" className="new-messages" onClick={() => { scrollToBottom(); setNewBelow(false); }}>
            Mensajes nuevos
          </button>
        )}
      </div>
      <div className="typing" role="status">{typingLabel ?? " "}</div>
      <Composer ref={composer} serverId={serverId} channelId={channel.id} channelName={channel.name} members={members} onSubmit={submit} />
      {deleting && (
        <ConfirmDialog
          title="Borrar mensaje"
          message="¿Seguro que quieres borrar este mensaje? Esta acción no se puede deshacer."
          confirmLabel="Borrar mensaje"
          onClose={() => setDeleting(null)}
          onConfirm={async () => {
            await messagesApi.remove(serverId, channel.id, deleting.id);
            dispatch({ type: "deleted", messageId: deleting.id });
          }}
        />
      )}
    </section>
  );
}
