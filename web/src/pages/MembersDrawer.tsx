import { useState, type KeyboardEvent, type RefObject } from "react";
import type { Member, Role } from "../api/types";
import { groupMembers } from "../chat/members";
import { Alert } from "../components/Alert";
import { Avatar } from "../components/Avatar";
import { CloseIcon } from "../components/icons";
import { canModerate } from "../moderation/permissions";
import type { MemberModerationAction } from "../moderation/MemberModerationDialog";
import { ROLE_LABEL } from "./labels";
import { MEMBERS_DRAWER_ID } from "./membersOpen";

type Actor = { id: string | undefined; role: Role };

function MemberRow({ member, actor, onAction }: { member: Member; actor: Actor; onAction: (action: MemberModerationAction) => void }) {
  const status = member.online ? "En línea" : "Desconectado";
  return (
    <li className={`member-row${member.online ? "" : " offline"}`}>
      <span className="member-avatar-wrap">
        <Avatar className="member-avatar" userId={member.userId} avatarId={member.avatarId} name={member.displayName} />
        <span className={`presence ${member.online ? "online" : "offline"}`} role="img" aria-label={status} title={status} />
      </span>
      <span className="member-name" title={member.displayName}>{member.displayName}</span>
      <span className={`role role-${member.role.toLowerCase()}`}>{ROLE_LABEL[member.role]}</span>
      {canModerate(actor, { id: member.userId, role: member.role }) && (
        <span className="member-mod" role="group" aria-label={`Moderar a ${member.displayName}`}>
          <button type="button" className="icon" aria-label={`Expulsar a ${member.displayName}`} onClick={() => onAction({ kind: "kick", member })}>Expulsar</button>
          <button type="button" className="icon" aria-label={`Vetar a ${member.displayName}`} onClick={() => onAction({ kind: "ban", member })}>Vetar</button>
        </span>
      )}
    </li>
  );
}

function Group({ label, members, actor, onAction }: { label: string; members: Member[]; actor: Actor; onAction: (action: MemberModerationAction) => void }) {
  if (members.length === 0) return null;
  return (
    <section>
      <h3 className="member-group">{label} — {members.length}</h3>
      <ul className="members">
        {members.map((m) => <MemberRow key={m.userId} member={m} actor={actor} onAction={onAction} />)}
      </ul>
    </section>
  );
}

/**
 * Cajón de miembros con buscador. Solo se monta con el cajón abierto (el padre decide);
 * Escape con el foco dentro lo cierra y devuelve el foco al botón de la cabecera (`returnFocus`).
 */
export function MembersDrawer({ members, error, actor, onAction, onClose, returnFocus }: {
  members: Member[] | null;
  error?: string;
  actor: Actor;
  onAction: (action: MemberModerationAction) => void;
  onClose: () => void;
  /** Al cerrar (con «×» o Escape) el foco pasa aquí: el cajón se desmonta y, si no, el foco se perdería. */
  returnFocus: RefObject<HTMLElement | null>;
}) {
  const [query, setQuery] = useState("");
  const { online, offline } = groupMembers(members ?? [], query);

  function close() {
    onClose();
    returnFocus.current?.focus();
  }

  function keyDown(event: KeyboardEvent<HTMLElement>) {
    if (event.key !== "Escape" || event.defaultPrevented) return;
    event.preventDefault();
    close();
  }

  return (
    <aside id={MEMBERS_DRAWER_ID} className="members-panel" aria-label="Miembros" onKeyDown={keyDown}>
      <div className="members-head">
        <h2>Miembros{members ? ` (${members.length})` : ""}</h2>
        <button type="button" className="members-close ghost" aria-label="Cerrar miembros" title="Cerrar miembros" onClick={close}>
          <CloseIcon />
        </button>
      </div>
      <div className="members-search">
        <input type="search" aria-label="Buscar miembros" placeholder="Buscar…" value={query} onChange={(e) => setQuery(e.target.value)} />
      </div>
      <div className="members-body">
        <Alert message={error} />
        {members && (
          <>
            <Group label="EN LÍNEA" members={online} actor={actor} onAction={onAction} />
            <Group label="DESCONECTADOS" members={offline} actor={actor} onAction={onAction} />
            {online.length + offline.length === 0 && <p className="members-empty">Nadie coincide con la búsqueda</p>}
          </>
        )}
      </div>
    </aside>
  );
}
