import { useState } from "react";
import { Link, Navigate, useNavigate, useParams } from "react-router-dom";
import { channelsApi, membersApi } from "../api/client";
import { hasRole, type Channel, type ChannelType, type Member } from "../api/types";
import { Alert } from "../components/Alert";
import { ConfirmDialog, NameDialog } from "../components/Dialogs";
import { useLoad } from "../hooks";
import { ROLE_LABEL } from "./labels";
import { useServers } from "./ServersContext";

type Dialog =
  | { kind: "create"; type: ChannelType }
  | { kind: "rename"; channel: Channel }
  | { kind: "delete"; channel: Channel };

function ChannelRow({ channel, selected, canManage, onRename, onDelete }: {
  channel: Channel;
  selected: boolean;
  canManage: boolean;
  onRename: () => void;
  onDelete: () => void;
}) {
  const voice = channel.type === "Voice";
  const prefix = voice ? "Voz" : "#";
  return (
    <li className="channel-row">
      {voice ? (
        // Los canales de voz se listan, pero la voz llega en la Fase 3: no hacen nada.
        <span className="channel disabled" aria-disabled="true" title="La voz llega en la Fase 3">
          <span className="channel-prefix" aria-hidden="true">{prefix}</span> <span className="visually-hidden">Canal de voz </span>{channel.name}
        </span>
      ) : (
        <Link className={`channel${selected ? " active" : ""}`} aria-current={selected ? "page" : undefined} to={`/servers/${channel.serverId}/channels/${channel.id}`}>
          <span className="channel-prefix" aria-hidden="true">{prefix}</span> <span className="visually-hidden">Canal de texto </span>{channel.name}
        </Link>
      )}
      {canManage && (
        <span className="channel-actions">
          <button type="button" className="icon" onClick={onRename} aria-label={`Renombrar ${channel.name}`}>Editar</button>
          <button type="button" className="icon" onClick={onDelete} aria-label={`Borrar ${channel.name}`}>Borrar</button>
        </span>
      )}
    </li>
  );
}

function MemberList({ members }: { members: Member[] }) {
  return (
    <ul className="members">
      {members.map((m) => (
        <li key={m.userId}>
          <span className="avatar small" aria-hidden="true">{m.displayName.charAt(0).toUpperCase()}</span>
          <span className="member-name">{m.displayName}</span>
          <span className={`role role-${m.role.toLowerCase()}`}>{ROLE_LABEL[m.role]}</span>
        </li>
      ))}
    </ul>
  );
}

export function ServerView() {
  const { serverId = "", channelId } = useParams();
  const { servers } = useServers();
  const navigate = useNavigate();
  const server = servers.find((s) => s.id === serverId);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const channels = useLoad(() => channelsApi.list(serverId), `channels:${serverId}`);
  const members = useLoad(() => membersApi.list(serverId), `members:${serverId}`);

  if (!server) return <Navigate to="/" replace />;

  const canManage = hasRole(server.role, "Admin");
  const all = channels.data ?? [];
  const text = all.filter((c) => c.type === "Text");
  const voice = all.filter((c) => c.type === "Voice");
  const current = text.find((c) => c.id === channelId) ?? text[0];

  return (
    <div className="server-view">
      <aside className="sidebar" aria-label="Canales">
        <header className="sidebar-header">
          <h1 title={server.name}>{server.name}</h1>
          <Link to={`/servers/${server.id}/settings`} className="link">Ajustes</Link>
        </header>
        <Alert message={channels.error?.message} />
        {(["Texto", "Voz"] as const).map((label) => {
          const group = label === "Texto" ? text : voice;
          const type = label === "Texto" ? "Text" : "Voice";
          return (
            <section key={label} aria-label={`Canales de ${label.toLowerCase()}`}>
              <div className="group-header">
                <h2>{label}</h2>
                {canManage && (
                  <button type="button" className="icon" aria-label={`Crear canal de ${label.toLowerCase()}`} onClick={() => setDialog({ kind: "create", type })}>
                    Crear
                  </button>
                )}
              </div>
              <ul>
                {group.map((channel) => (
                  <ChannelRow
                    key={channel.id}
                    channel={channel}
                    selected={type === "Text" && channel.id === current?.id}
                    canManage={canManage}
                    onRename={() => setDialog({ kind: "rename", channel })}
                    onDelete={() => setDialog({ kind: "delete", channel })}
                  />
                ))}
              </ul>
            </section>
          );
        })}
      </aside>

      <main className="content">
        <header className="content-header">
          <h2>{current ? `# ${current.name}` : "Sin canales de texto"}</h2>
        </header>
        <div className="placeholder">
          <p>El chat llega en la Fase 2</p>
        </div>
      </main>

      <aside className="members-panel" aria-label="Miembros">
        <h2>Miembros{members.data ? ` (${members.data.length})` : ""}</h2>
        <Alert message={members.error?.message} />
        {members.data && <MemberList members={members.data} />}
      </aside>

      {dialog?.kind === "create" && (
        <NameDialog
          title="Crear canal"
          label="Nombre del canal"
          submitLabel="Crear"
          withType
          initialType={dialog.type}
          onClose={() => setDialog(null)}
          onSubmit={async (name, type) => {
            const created = await channelsApi.create(serverId, name, type);
            channels.setData((previous) => [...(previous ?? []), created]);
          }}
        />
      )}
      {dialog?.kind === "rename" && (
        <NameDialog
          title="Renombrar canal"
          label="Nuevo nombre"
          submitLabel="Guardar"
          initialName={dialog.channel.name}
          onClose={() => setDialog(null)}
          onSubmit={async (name) => {
            const updated = await channelsApi.rename(serverId, dialog.channel.id, name);
            channels.setData((previous) => (previous ?? []).map((c) => (c.id === updated.id ? updated : c)));
          }}
        />
      )}
      {dialog?.kind === "delete" && (
        <ConfirmDialog
          title="Borrar canal"
          message={`¿Seguro que quieres borrar el canal «${dialog.channel.name}»? Esta acción no se puede deshacer.`}
          confirmLabel="Borrar canal"
          onClose={() => setDialog(null)}
          onConfirm={async () => {
            await channelsApi.remove(serverId, dialog.channel.id);
            channels.setData((previous) => (previous ?? []).filter((c) => c.id !== dialog.channel.id));
            if (dialog.channel.id === current?.id) void navigate(`/servers/${serverId}`, { replace: true });
          }}
        />
      )}
    </div>
  );
}
