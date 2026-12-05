import { useState, type FormEvent } from "react";
import { Link, Navigate, useNavigate, useParams } from "react-router-dom";
import { invitesApi, membersApi, serversApi } from "../api/client";
import { ApiError } from "../api/errors";
import { hasRole, type Invite, type Member, type Role, type Server } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { Alert } from "../components/Alert";
import { ConfirmDialog } from "../components/Dialogs";
import { Field } from "../components/Field";
import { errorText, useLoad } from "../hooks";
import { inviteLink, ROLE_LABEL } from "./labels";
import { useServers } from "./ServersContext";

const EXPIRY_OPTIONS = [
  { value: "", label: "Sin caducidad", ms: 0 },
  { value: "1h", label: "1 hora", ms: 3_600_000 },
  { value: "1d", label: "1 día", ms: 86_400_000 },
  { value: "7d", label: "7 días", ms: 7 * 86_400_000 },
  { value: "30d", label: "30 días", ms: 30 * 86_400_000 },
];

function formatDate(value: string): string {
  return new Date(value).toLocaleString("es");
}

function GeneralSection({ server }: { server: Server }) {
  const { upsert, remove } = useServers();
  const navigate = useNavigate();
  const canRename = hasRole(server.role, "Admin");
  const isOwner = server.role === "Owner";
  const [name, setName] = useState(server.name);
  const [error, setError] = useState<Error | null>(null);
  const [saved, setSaved] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);

  async function save(event: FormEvent) {
    event.preventDefault();
    setError(null);
    setSaved(false);
    try {
      upsert(await serversApi.rename(server.id, name));
      setSaved(true);
    } catch (e) {
      setError(e instanceof Error ? e : new Error(String(e)));
    }
  }

  const apiError = error instanceof ApiError ? error : null;
  return (
    <section aria-labelledby="general-title">
      <h2 id="general-title">General</h2>
      {canRename ? (
        <form onSubmit={save} noValidate className="inline-form">
          <Field label="Nombre del servidor" value={name} maxLength={100} onChange={(e) => setName(e.target.value)} error={apiError?.field("name")} />
          <button type="submit">Guardar</button>
        </form>
      ) : (
        <p>Nombre: <strong>{server.name}</strong></p>
      )}
      {error && !apiError?.hasFieldErrors && <Alert message={error.message} />}
      {saved && <p role="status" className="ok">Nombre actualizado.</p>}
      {isOwner && (
        <div className="danger-zone">
          <h3>Zona de peligro</h3>
          <button type="button" className="danger" onClick={() => setConfirmDelete(true)}>Borrar servidor</button>
        </div>
      )}
      {confirmDelete && (
        <ConfirmDialog
          title="Borrar servidor"
          message={`¿Seguro que quieres borrar «${server.name}»? Se perderán sus canales e invitaciones. Esta acción no se puede deshacer.`}
          confirmLabel="Borrar servidor"
          onClose={() => setConfirmDelete(false)}
          onConfirm={async () => {
            await serversApi.remove(server.id);
            remove(server.id);
            void navigate("/", { replace: true });
          }}
        />
      )}
    </section>
  );
}

function InviteRow({ invite, onRevoke }: { invite: Invite; onRevoke: () => void }) {
  const [copied, setCopied] = useState<"ok" | "fail" | null>(null);
  const link = inviteLink(invite.code);

  async function copy() {
    try {
      await navigator.clipboard.writeText(link);
      setCopied("ok");
    } catch {
      setCopied("fail");
    }
  }

  return (
    <li className="invite">
      <input readOnly value={link} aria-label="Enlace de invitación" onFocus={(e) => e.currentTarget.select()} />
      <span className="meta">
        {invite.uses}{invite.maxUses ? ` / ${invite.maxUses}` : ""} usos
        {" · "}{invite.expiresAt ? `caduca ${formatDate(invite.expiresAt)}` : "sin caducidad"}
      </span>
      <button type="button" className="secondary" onClick={() => void copy()}>Copiar enlace</button>
      <button type="button" className="danger" onClick={onRevoke}>Revocar</button>
      {copied && (
        <span role="status" className={copied === "ok" ? "ok" : "field-error"}>
          {copied === "ok" ? "Enlace copiado." : "No se pudo copiar; selecciónalo y cópialo a mano."}
        </span>
      )}
    </li>
  );
}

function InvitesSection({ serverId }: { serverId: string }) {
  const invites = useLoad(() => invitesApi.list(serverId), `invites:${serverId}`);
  const [expiry, setExpiry] = useState("");
  const [maxUses, setMaxUses] = useState("");
  const [error, setError] = useState<Error | null>(null);
  const [revoking, setRevoking] = useState<Invite | null>(null);

  async function create(event: FormEvent) {
    event.preventDefault();
    setError(null);
    const ms = EXPIRY_OPTIONS.find((o) => o.value === expiry)?.ms ?? 0;
    const uses = maxUses.trim() === "" ? null : Number(maxUses);
    try {
      const created = await invitesApi.create(serverId, ms ? new Date(Date.now() + ms).toISOString() : null, uses);
      invites.setData((previous) => [created, ...(previous ?? [])]);
    } catch (e) {
      setError(e instanceof Error ? e : new Error(String(e)));
    }
  }

  const apiError = error instanceof ApiError ? error : null;
  return (
    <section aria-labelledby="invites-title">
      <h2 id="invites-title">Invitaciones</h2>
      <form onSubmit={create} noValidate className="inline-form">
        <div className="field">
          <label htmlFor="invite-expiry">Caducidad</label>
          <select id="invite-expiry" value={expiry} onChange={(e) => setExpiry(e.target.value)}>
            {EXPIRY_OPTIONS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
          </select>
          {apiError?.field("expiresAt") && <p className="field-error">{apiError.field("expiresAt")}</p>}
        </div>
        <Field label="Usos máximos (opcional)" type="number" min={1} max={1000} value={maxUses} onChange={(e) => setMaxUses(e.target.value)} error={apiError?.field("maxUses")} />
        <button type="submit">Crear invitación</button>
      </form>
      {error && !apiError?.hasFieldErrors && <Alert message={error.message} />}
      <Alert message={invites.error?.message} />
      {invites.data && invites.data.length === 0 && <p className="muted">No hay invitaciones activas.</p>}
      <ul className="invites">
        {(invites.data ?? []).map((invite) => (
          <InviteRow key={invite.id} invite={invite} onRevoke={() => setRevoking(invite)} />
        ))}
      </ul>
      {revoking && (
        <ConfirmDialog
          title="Revocar invitación"
          message="El enlace dejará de funcionar. ¿Quieres revocarlo?"
          confirmLabel="Revocar"
          onClose={() => setRevoking(null)}
          onConfirm={async () => {
            await invitesApi.revoke(serverId, revoking.id);
            invites.setData((previous) => (previous ?? []).filter((i) => i.id !== revoking.id));
          }}
        />
      )}
    </section>
  );
}

type MemberAction = { kind: "kick"; member: Member } | { kind: "leave" };

function MembersSection({ server }: { server: Server }) {
  const { user } = useAuth();
  const { remove } = useServers();
  const navigate = useNavigate();
  const members = useLoad(() => membersApi.list(server.id), `members:${server.id}`);
  const [action, setAction] = useState<MemberAction | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const isOwner = server.role === "Owner";

  // La API decide: esto solo evita mostrar botones que sabemos que serán rechazados.
  function canKick(member: Member): boolean {
    if (member.userId === user?.id) return false;
    return isOwner || (server.role === "Admin" && member.role === "Member");
  }

  async function changeRole(member: Member, role: Exclude<Role, "Owner">) {
    setActionError(null);
    try {
      await membersApi.changeRole(server.id, member.userId, role);
      members.setData((previous) => (previous ?? []).map((m) => (m.userId === member.userId ? { ...m, role } : m)));
    } catch (e) {
      setActionError(errorText(e));
      members.reload();
    }
  }

  return (
    <section aria-labelledby="members-title">
      <h2 id="members-title">Miembros</h2>
      <Alert message={members.error?.message ?? actionError} />
      <ul className="member-table">
        {(members.data ?? []).map((member) => (
          <li key={member.userId}>
            <span className="member-name">{member.displayName}{member.userId === user?.id ? " (tú)" : ""}</span>
            {isOwner && member.role !== "Owner" && member.userId !== user?.id ? (
              <select
                aria-label={`Rol de ${member.displayName}`}
                value={member.role}
                onChange={(e) => void changeRole(member, e.target.value as Exclude<Role, "Owner">)}
              >
                <option value="Member">{ROLE_LABEL.Member}</option>
                <option value="Admin">{ROLE_LABEL.Admin}</option>
              </select>
            ) : (
              <span className={`role role-${member.role.toLowerCase()}`}>{ROLE_LABEL[member.role]}</span>
            )}
            {canKick(member) && (
              <button type="button" className="danger" onClick={() => setAction({ kind: "kick", member })} aria-label={`Expulsar a ${member.displayName}`}>
                Expulsar
              </button>
            )}
          </li>
        ))}
      </ul>
      {!isOwner && (
        <div className="danger-zone">
          <button type="button" className="danger" onClick={() => setAction({ kind: "leave" })}>Abandonar servidor</button>
        </div>
      )}
      {action?.kind === "kick" && (
        <ConfirmDialog
          title="Expulsar miembro"
          message={`¿Seguro que quieres expulsar a ${action.member.displayName}?`}
          confirmLabel="Expulsar"
          onClose={() => setAction(null)}
          onConfirm={async () => {
            await membersApi.kick(server.id, action.member.userId);
            members.setData((previous) => (previous ?? []).filter((m) => m.userId !== action.member.userId));
          }}
        />
      )}
      {action?.kind === "leave" && (
        <ConfirmDialog
          title="Abandonar servidor"
          message={`¿Seguro que quieres abandonar «${server.name}»? Necesitarás una invitación para volver.`}
          confirmLabel="Abandonar"
          onClose={() => setAction(null)}
          onConfirm={async () => {
            await membersApi.leave(server.id);
            remove(server.id);
            void navigate("/", { replace: true });
          }}
        />
      )}
    </section>
  );
}

export function SettingsPage() {
  const { serverId = "" } = useParams();
  const { servers } = useServers();
  const server = servers.find((s) => s.id === serverId);
  if (!server) return <Navigate to="/" replace />;

  return (
    <main className="settings">
      <header>
        <Link to={`/servers/${server.id}`} className="link">Volver al servidor</Link>
        <h1>Ajustes de {server.name}</h1>
        <p className="muted">Tu rol: {ROLE_LABEL[server.role]}</p>
      </header>
      <GeneralSection key={server.id} server={server} />
      {hasRole(server.role, "Admin") && <InvitesSection serverId={server.id} />}
      <MembersSection server={server} />
    </main>
  );
}
