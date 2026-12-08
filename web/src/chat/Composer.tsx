import { useEffect, useImperativeHandle, useLayoutEffect, useMemo, useRef, useState, type ChangeEvent, type DragEvent, type KeyboardEvent, type Ref } from "react";
import { attachmentsApi } from "../api/client";
import type { Member } from "../api/types";
import { SendIcon } from "../components/icons";
import { errorText } from "../hooks";
import { useRealtime } from "../realtime/RealtimeContext";
import { formatSize, prepareUpload, uploadToStorage, UploadCancelled, validateFiles } from "./attachments";
import { filterMembers, mentionQuery, MAX_CONTENT_LENGTH, toWire, type MentionPick } from "./mentions";
import { createTypingThrottle } from "./typing";

export interface Outgoing {
  content: string;
  attachmentIds: string[];
  fileNames: string[];
}

interface Draft {
  localId: string;
  file: File;
  status: "uploading" | "ready" | "error";
  progress: number;
  attachmentId?: string;
  error?: string;
  controller: AbortController;
}

/** Lo que el padre puede hacer con el compositor. */
export interface ComposerHandle {
  /** Pone `text` como borrador (sin enviarlo), enfoca el campo y deja el cursor al final. */
  fill: (text: string) => void;
}

interface Props {
  ref?: Ref<ComposerHandle>;
  serverId: string;
  channelId: string;
  channelName: string;
  members: Member[];
  onSubmit: (message: Outgoing) => void;
}

const COUNTER_FROM = 1800;

export function Composer({ ref, serverId, channelId, channelName, members, onSubmit }: Props) {
  const { client } = useRealtime();
  const [text, setText] = useState("");
  const [picks, setPicks] = useState<MentionPick[]>([]);
  const [caret, setCaret] = useState(0);
  const [activeIndex, setActiveIndex] = useState(0);
  const [dismissed, setDismissed] = useState(false);
  const [drafts, setDrafts] = useState<Draft[]>([]);
  const [problems, setProblems] = useState<string[]>([]);
  const [dragging, setDragging] = useState(false);
  const textarea = useRef<HTMLTextAreaElement>(null);
  const nextCaret = useRef<number | null>(null);
  const draftsRef = useRef<Draft[]>([]);
  const sequence = useRef(0);

  useEffect(() => {
    draftsRef.current = drafts;
  });
  // Al desmontar (cambio de canal) se cancelan las subidas en curso.
  useEffect(() => () => draftsRef.current.forEach((d) => d.status === "uploading" && d.controller.abort()), []);

  useLayoutEffect(() => {
    if (nextCaret.current !== null && textarea.current) {
      textarea.current.setSelectionRange(nextCaret.current, nextCaret.current);
      nextCaret.current = null;
    }
  });

  useImperativeHandle(ref, () => ({
    fill(value: string) {
      nextCaret.current = value.length;
      setText(value);
      setPicks([]);
      setCaret(value.length);
      setActiveIndex(0);
      setDismissed(true);
      textarea.current?.focus();
    },
  }), []);

  // «Escribiendo»: como mucho un aviso cada 3 s.
  const throttle = useMemo(() => createTypingThrottle(() => client?.typing(serverId, channelId)), [client, serverId, channelId]);

  const query = mentionQuery(text, caret);
  const options = query && !dismissed ? filterMembers(members, query.query) : [];
  const open = options.length > 0;
  const active = Math.min(activeIndex, Math.max(options.length - 1, 0));

  const wire = toWire(text, picks).trim();
  const uploading = drafts.some((d) => d.status === "uploading");
  const ready = drafts.filter((d) => d.status === "ready");
  const tooLong = wire.length > MAX_CONTENT_LENGTH;
  const canSend = !uploading && !tooLong && (wire.length > 0 || ready.length > 0);

  function updateDraft(localId: string, patch: Partial<Draft>) {
    setDrafts((current) => current.map((d) => (d.localId === localId ? { ...d, ...patch } : d)));
  }

  async function upload(draft: Draft) {
    try {
      const target = await prepareUpload(() =>
        attachmentsApi.prepare(serverId, channelId, draft.file.name, draft.file.type || "application/octet-stream", draft.file.size),
      );
      await uploadToStorage(draft.file, target, (progress) => updateDraft(draft.localId, { progress }), draft.controller.signal);
      updateDraft(draft.localId, { status: "ready", progress: 1, attachmentId: target.attachmentId });
    } catch (error) {
      if (error instanceof UploadCancelled) return;
      updateDraft(draft.localId, { status: "error", error: errorText(error) });
    }
  }

  function addFiles(files: FileList | File[]) {
    const { accepted, errors } = validateFiles([...files], drafts.length);
    setProblems(errors);
    const created = accepted.map<Draft>((file) => ({
      localId: `draft-${++sequence.current}`, file, status: "uploading", progress: 0, controller: new AbortController(),
    }));
    if (created.length === 0) return;
    setDrafts((current) => [...current, ...created]);
    created.forEach((draft) => void upload(draft));
  }

  function removeDraft(draft: Draft) {
    draft.controller.abort();
    setDrafts((current) => current.filter((d) => d.localId !== draft.localId));
  }

  function change(event: ChangeEvent<HTMLTextAreaElement>) {
    setText(event.target.value);
    setCaret(event.target.selectionStart);
    setActiveIndex(0);
    setDismissed(false);
    if (event.target.value.trim()) throttle.ping();
  }

  function pick(member: Member) {
    if (!query) return;
    const insert = `@${member.displayName} `;
    const next = text.slice(0, query.start) + insert + text.slice(caret);
    nextCaret.current = query.start + insert.length;
    setText(next);
    setCaret(query.start + insert.length);
    setPicks((current) => (current.some((p) => p.userId === member.userId) ? current : [...current, { userId: member.userId, displayName: member.displayName }]));
  }

  function send() {
    if (!canSend) return;
    onSubmit({ content: wire, attachmentIds: ready.map((d) => d.attachmentId!), fileNames: ready.map((d) => d.file.name) });
    setText("");
    setPicks([]);
    setCaret(0);
    setDrafts([]);
    setProblems([]);
  }

  function keyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (open) {
      if (event.key === "ArrowDown") { event.preventDefault(); setActiveIndex((active + 1) % options.length); return; }
      if (event.key === "ArrowUp") { event.preventDefault(); setActiveIndex((active - 1 + options.length) % options.length); return; }
      if (event.key === "Enter" || event.key === "Tab") { event.preventDefault(); pick(options[active]!); return; }
      if (event.key === "Escape") { event.preventDefault(); setDismissed(true); return; }
    }
    if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault();
      send();
    }
  }

  function dragOver(event: DragEvent) {
    if (!event.dataTransfer.types.includes("Files")) return;
    event.preventDefault();
    setDragging(true);
  }

  function drop(event: DragEvent) {
    event.preventDefault();
    setDragging(false);
    if (event.dataTransfer.files.length > 0) addFiles(event.dataTransfer.files);
  }

  const listId = "mention-options";
  return (
    <div
      className={`composer${dragging ? " dragging" : ""}`}
      onDragEnter={dragOver}
      onDragOver={dragOver}
      onDragLeave={() => setDragging(false)}
      onDrop={drop}
    >
      {problems.length > 0 && (
        <ul className="alert" role="alert">{problems.map((p) => <li key={p}>{p}</li>)}</ul>
      )}
      {drafts.length > 0 && (
        <ul className="drafts" aria-label="Archivos adjuntos">
          {drafts.map((d) => (
            <li key={d.localId}>
              <span className="draft-name">{d.file.name}</span>
              <span className="muted"> ({formatSize(d.file.size)})</span>
              {d.status === "uploading" && <progress max={1} value={d.progress} aria-label={`Subiendo ${d.file.name}`} />}
              {d.status === "ready" && <span className="ok"> Listo</span>}
              {d.status === "error" && <span className="field-error" role="alert"> {d.error}</span>}
              <button type="button" className="icon" onClick={() => removeDraft(d)} aria-label={d.status === "uploading" ? `Cancelar la subida de ${d.file.name}` : `Quitar ${d.file.name}`}>
                {d.status === "uploading" ? "Cancelar" : "Quitar"}
              </button>
            </li>
          ))}
        </ul>
      )}
      <div className="composer-row">
        <label className="attach">
          <span className="visually-hidden">Adjuntar archivos</span>
          <span aria-hidden="true" className="attach-icon">+</span>
          <input
            type="file"
            multiple
            data-testid="file-input"
            className="visually-hidden"
            onChange={(e) => { if (e.target.files) addFiles(e.target.files); e.target.value = ""; }}
          />
        </label>
        <div className="composer-input">
          <textarea
            ref={textarea}
            value={text}
            rows={1}
            aria-label={`Mensaje en ${channelName}`}
            placeholder={`Escribe en #${channelName}`}
            aria-autocomplete="list"
            aria-controls={open ? listId : undefined}
            aria-activedescendant={open ? `${listId}-${active}` : undefined}
            onChange={change}
            onSelect={(e) => setCaret(e.currentTarget.selectionStart)}
            onKeyDown={keyDown}
          />
          {open && (
            <ul id={listId} role="listbox" aria-label="Miembros" className="mention-options">
              {options.map((m, i) => (
                <li
                  key={m.userId}
                  id={`${listId}-${i}`}
                  role="option"
                  aria-selected={i === active}
                  className={i === active ? "active" : undefined}
                  onMouseDown={(e) => { e.preventDefault(); pick(m); }}
                >
                  {m.displayName}
                </li>
              ))}
            </ul>
          )}
        </div>
        <button type="button" className="send" onClick={send} disabled={!canSend} aria-label="Enviar" title="Enviar">
          <SendIcon />
        </button>
      </div>
      <div className="composer-foot">
        <span className="hint">Enter envía · Shift+Enter nueva línea</span>
        {wire.length >= COUNTER_FROM && (
          <span className={tooLong ? "field-error" : "muted"} role={tooLong ? "alert" : undefined}>
            {wire.length}/{MAX_CONTENT_LENGTH}
          </span>
        )}
      </div>
    </div>
  );
}
