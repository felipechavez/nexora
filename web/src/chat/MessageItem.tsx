import { useState, type KeyboardEvent } from "react";
import type { Member, Message } from "../api/types";
import { Avatar } from "../components/Avatar";
import { errorText } from "../hooks";
import { AttachmentView } from "./AttachmentView";
import { timeLabel } from "./format";
import { MessageContent } from "./MessageContent";
import { fromWire, MAX_CONTENT_LENGTH, toWire, type MentionPick } from "./mentions";

interface Props {
  serverId: string;
  message: Message;
  grouped: boolean;
  members: Member[];
  userId: string;
  canModerate: boolean;
  onEdit: (message: Message, content: string) => Promise<void>;
  onDelete: (message: Message) => void;
  onMediaLoad: () => void;
}

function Editor({ message, members, onSave, onCancel }: {
  message: Message;
  members: Member[];
  onSave: (content: string) => Promise<void>;
  onCancel: () => void;
}) {
  const [initial] = useState(() => fromWire(message.content, members));
  const [text, setText] = useState(initial.text);
  const [picks] = useState<MentionPick[]>(initial.picks);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const wire = toWire(text, picks).trim();
  const hasAttachments = message.attachments.length > 0;
  const valid = wire.length <= MAX_CONTENT_LENGTH && (wire.length > 0 || hasAttachments);

  async function save() {
    if (!valid || busy) return;
    if (wire === message.content) return onCancel();
    setBusy(true);
    setError(null);
    try {
      await onSave(wire);
    } catch (e) {
      setError(errorText(e));
      setBusy(false);
    }
  }

  function keyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (event.key === "Escape") {
      event.preventDefault();
      onCancel();
    } else if (event.key === "Enter" && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault();
      void save();
    }
  }

  return (
    <div className="message-editor">
      <textarea
        autoFocus
        value={text}
        rows={Math.min(8, text.split("\n").length + 1)}
        aria-label="Editar mensaje"
        onChange={(e) => setText(e.target.value)}
        onKeyDown={keyDown}
      />
      {error && <p className="field-error" role="alert">{error}</p>}
      <span className="hint">Esc cancela, Enter guarda.</span>
      <span className="actions inline">
        <button type="button" className="secondary" onClick={onCancel}>Cancelar</button>
        <button type="button" onClick={() => void save()} disabled={busy || !valid}>Guardar</button>
      </span>
    </div>
  );
}

export function MessageItem({ serverId, message, grouped, members, userId, canModerate, onEdit, onDelete, onMediaLoad }: Props) {
  const [editing, setEditing] = useState(false);

  if (message.deleted) {
    return <li className="message deleted muted" data-message-id={message.id}><em>Este mensaje se ha eliminado.</em></li>;
  }

  const mine = message.author.id === userId;
  const canDelete = mine || canModerate;
  return (
    <li className={`message${grouped ? " grouped" : ""}`} data-message-id={message.id}>
      {!grouped && (
        // Los ex-miembros no están en la lista: se quedan con la inicial.
        <Avatar className="message-avatar" userId={message.author.id} avatarId={members.find((m) => m.userId === message.author.id)?.avatarId} name={message.author.displayName} />
      )}
      <div className="message-main">
        {!grouped && (
          <div className="message-head">
            <span className="message-author">{message.author.displayName}</span>
            <time dateTime={message.createdAt}>{timeLabel(message.createdAt)}</time>
          </div>
        )}
        <div className="message-body">
          {editing ? (
            <Editor
              message={message}
              members={members}
              onCancel={() => setEditing(false)}
              onSave={async (content) => {
                await onEdit(message, content);
                setEditing(false);
              }}
            />
          ) : (
            <>
              {message.content && (
                <p className="message-text">
                  <MessageContent content={message.content} members={members} userId={userId} />
                  {message.editedAt && <span className="edited muted"> (editado)</span>}
                </p>
              )}
              {message.attachments.length > 0 && (
                <ul className="attachments">
                  {message.attachments.map((a) => (
                    <li key={a.id}>
                      <AttachmentView serverId={serverId} channelId={message.channelId} attachment={a} onMediaLoad={onMediaLoad} />
                    </li>
                  ))}
                </ul>
              )}
            </>
          )}
        </div>
      </div>
      {!editing && (mine || canDelete) && (
        <span className="message-actions">
          {mine && <button type="button" className="icon" onClick={() => setEditing(true)} aria-label="Editar mensaje">Editar</button>}
          {canDelete && <button type="button" className="icon" onClick={() => onDelete(message)} aria-label="Borrar mensaje">Borrar</button>}
        </span>
      )}
    </li>
  );
}
