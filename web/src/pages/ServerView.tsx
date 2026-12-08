import { useEffect, useMemo, useState } from "react";
import { Link, Navigate, useNavigate, useParams } from "react-router-dom";
import { channelsApi, membersApi } from "../api/client";
import { hasRole, type Channel, type ChannelType, type Member, type Role } from "../api/types";
import { ChatChannel } from "../chat/ChatChannel";
import { useUnread } from "../chat/UnreadContext";
import { sortMembers } from "../chat/members";
import { formatCount } from "../chat/unread";
import { Alert } from "../components/Alert";
import { ConfirmDialog, NameDialog } from "../components/Dialogs";
import { useLoad } from "../hooks";
import { useRealtime, useRealtimeEvent } from "../realtime/RealtimeContext";
import { useAuth } from "../auth/AuthContext";
import { MemberModerationDialog, type MemberModerationAction } from "../moderation/MemberModerationDialog";
import { canModerate } from "../moderation/permissions";
import { useVoice } from "../voice/VoiceContext";
import { VoiceParticipants, type VoiceModeration } from "../voice/VoiceParticipants";
import { StreamStage } from "../voice/StreamStage";
import { LockIcon } from "../voice/icons";
import { participantsOf } from "../voice/state";
import { ROLE_LABEL } from "./labels";
import { useServers } from "./ServersContext";

type Dialog =
  | { kind: "create"; type: ChannelType }
  | { kind: "rename"; channel: Channel }
  | { kind: "delete"; channel: Channel };

function ChannelRow({ channel, serverName, selected, joined, unread, mentions, canManage, moderation, onJoin, onRename, onDelete }: {
  channel: Channel;
  serverName: string;
  selected: boolean;
  /** Estás conectado (o conectándote) a este canal de voz. */
  joined: boolean;
  unread: number;
  mentions: number;
  canManage: boolean;
  moderation?: VoiceModeration;
  onJoin: () => void;
  onRename: () => void;
  onDelete: () => void;
}) {
  const voice = channel.type === "Voice";
  const prefix = voice ? "Voz" : "#";
  return (
    <li className="channel-row">
      {voice ? (
        <VoiceChannelButton channel={channel} serverName={serverName} joined={joined} onJoin={onJoin} prefix={prefix} moderation={moderation} />
      ) : (
        <Link
          className={`channel${selected ? " active" : ""}${unread > 0 ? " unread" : ""}`}
          aria-current={selected ? "page" : undefined}
          to={`/servers/${channel.serverId}/channels/${channel.id}`}
        >
          <span className="channel-prefix" aria-hidden="true">{prefix}</span> <span className="visually-hidden">Canal de texto </span>{channel.name}
          {unread > 0 && <span className="count" data-testid="unread-count"><span className="visually-hidden"> {unread} sin leer</span><span aria-hidden="true">{formatCount(unread)}</span></span>}
          {mentions > 0 && <span className="badge" data-testid="mention-badge"><span className="visually-hidden"> {mentions} menciones</span><span aria-hidden="true">@{formatCount(mentions)}</span></span>}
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

/** Canal de voz: un clic entra; debajo, quién está dentro (también si tú no lo estás). */
function VoiceChannelButton({ channel, serverName, joined, onJoin, prefix, moderation }: { channel: Channel; serverName: string; joined: boolean; onJoin: () => void; prefix: string; moderation?: VoiceModeration }) {
  const { user } = useAuth();
  const { states, session, watchFrom } = useVoice();
  const speaking = useMemo(() => new Set(session?.channelId === channel.id ? session.speaking : []), [session, channel.id]);
  return (
    <div className="voice-channel">
      <button type="button" className={`channel voice${joined ? " active" : ""}`} aria-current={joined ? "true" : undefined} onClick={onJoin}>
        <span className="channel-prefix" aria-hidden="true">{prefix}</span> <span className="visually-hidden">Canal de voz </span>{channel.name}
        {channel.e2ee && <LockIcon label="Cifrado de extremo a extremo (hace falta la contraseña del canal)" />}
      </button>
      <VoiceParticipants channelName={channel.name} participants={participantsOf(states, channel.id)} speaking={speaking} currentUserId={user?.id} moderation={moderation}
        encryption={session?.channelId === channel.id && session.e2ee ? session.encryption : undefined}
        onWatch={(userId) => watchFrom({ serverId: channel.serverId, serverName, channelId: channel.id, channelName: channel.name, e2ee: channel.e2ee }, userId)}
      />
    </div>
  );
}

function MemberList({ members, actor, onAction }: { members: Member[]; actor: { id: string | undefined; role: Role }; onAction: (action: MemberModerationAction) => void }) {
  return (
    <ul className="members">
      {sortMembers(members).map((m) => (
        <li key={m.userId}>
          <span className="avatar small" aria-hidden="true">{m.displayName.charAt(0).toUpperCase()}</span>
          <span className="member-name">{m.displayName}</span>
          <span className={`presence ${m.online ? "online" : "offline"}`} role="img" aria-label={m.online ? "En línea" : "Desconectado"} title={m.online ? "En línea" : "Desconectado"} />
          <span className={`role role-${m.role.toLowerCase()}`}>{ROLE_LABEL[m.role]}</span>
          {canModerate(actor, { id: m.userId, role: m.role }) && (
            <span className="member-mod" role="group" aria-label={`Moderar a ${m.displayName}`}>
              <button type="button" className="icon" aria-label={`Expulsar a ${m.displayName}`} onClick={() => onAction({ kind: "kick", member: m })}>Expulsar</button>
              <button type="button" className="icon" aria-label={`Vetar a ${m.displayName}`} onClick={() => onAction({ kind: "ban", member: m })}>Vetar</button>
            </span>
          )}
        </li>
      ))}
    </ul>
  );
}

export function ServerView() {
  const { serverId = "", channelId } = useParams();
  const { servers } = useServers();
  const { ready } = useRealtime();
  const voiceChat = useVoice();
  const { unread, refreshServer, notificationPermission, requestNotifications } = useUnread();
  const navigate = useNavigate();
  const server = servers.find((s) => s.id === serverId);
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const [memberAction, setMemberAction] = useState<MemberModerationAction | null>(null);
  const { user } = useAuth();
  const channels = useLoad(() => channelsApi.list(serverId), `channels:${serverId}`);
  const members = useLoad(() => membersApi.list(serverId), `members:${serverId}`);

  // Al abrir un servidor (y al estar lista la conexión) se reajustan sus no leídos con la API.
  useEffect(() => {
    if (ready) refreshServer(serverId);
  }, [ready, serverId, refreshServer]);

  // El estado de voz del servidor se carga al abrirlo y tras cada Ready (el proveedor también lo hace con todos).
  const { loadServer } = voiceChat;
  useEffect(() => {
    if (ready) loadServer(serverId);
  }, [ready, serverId, loadServer]);

  // Si se renombra el canal de la llamada, el panel de voz lo refleja.
  const { updateNames } = voiceChat;
  const sessionChannelId = voiceChat.session?.serverId === serverId ? voiceChat.session.channelId : undefined;
  const sessionChannel = channels.data?.find((c) => c.id === sessionChannelId);
  useEffect(() => {
    if (sessionChannel) updateNames({ serverId, channelId: sessionChannel.id, channelName: sessionChannel.name });
  }, [serverId, sessionChannel, updateNames]);

  useRealtimeEvent("Ready", ({ reconnected }) => {
    members.reload();
    if (reconnected) channels.reload();
  });
  useRealtimeEvent("ChannelCreated", (e) => {
    if (e.serverId === serverId) channels.setData((prev) => (prev ?? []).some((c) => c.id === e.channel.id) ? prev : [...(prev ?? []), e.channel]);
  });
  useRealtimeEvent("ChannelUpdated", (e) => {
    if (e.serverId === serverId) channels.setData((prev) => (prev ?? []).map((c) => (c.id === e.channel.id ? e.channel : c)));
  });
  useRealtimeEvent("ChannelDeleted", (e) => {
    if (e.serverId !== serverId) return;
    channels.setData((prev) => (prev ?? []).filter((c) => c.id !== e.channelId));
    // Si era el canal abierto, la ruta pasa al primero que quede.
    if (e.channelId === channelId) void navigate(`/servers/${serverId}`, { replace: true });
  });
  useRealtimeEvent("MemberJoined", (e) => {
    if (e.serverId === serverId) members.setData((prev) => (prev ?? []).some((m) => m.userId === e.member.userId) ? prev : [...(prev ?? []), e.member]);
  });
  useRealtimeEvent("MemberLeft", (e) => {
    if (e.serverId === serverId) members.setData((prev) => (prev ?? []).filter((m) => m.userId !== e.userId));
  });
  useRealtimeEvent("MemberRoleChanged", (e) => {
    if (e.serverId === serverId) members.setData((prev) => (prev ?? []).map((m) => (m.userId === e.userId ? { ...m, role: e.role } : m)));
  });
  useRealtimeEvent("PresenceChanged", (e) => {
    members.setData((prev) => (prev ?? []).map((m) => (m.userId === e.userId ? { ...m, online: e.online } : m)));
  });

  const memberList = members.data;
  const knownMembers = useMemo(() => memberList ?? [], [memberList]);

  if (!server) return <Navigate to="/" replace />;

  const canManage = hasRole(server.role, "Admin");
  const actor = { id: user?.id, role: server.role };
  const roles = new Map(knownMembers.map((m) => [m.userId, m.role]));
  const moderation: VoiceModeration | undefined = canManage ? { serverId, actor, roleOf: (userId) => roles.get(userId) } : undefined;
  const all = channels.data ?? [];
  const text = all.filter((c) => c.type === "Text");
  const voice = all.filter((c) => c.type === "Voice");
  const current = text.find((c) => c.id === channelId) ?? text[0];
  // Con la llamada de este servidor activa, el área principal alterna entre el chat y las transmisiones.
  const inCall = voiceChat.session?.serverId === serverId && voiceChat.session.status !== "disconnected";
  const showStage = inCall && voiceChat.stageOpen;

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
                    serverName={server.name}
                    selected={type === "Text" && channel.id === current?.id}
                    joined={voiceChat.session?.channelId === channel.id && voiceChat.session.status !== "disconnected"}
                    unread={unread[serverId]?.[channel.id]?.unread ?? 0}
                    mentions={unread[serverId]?.[channel.id]?.mentions ?? 0}
                    canManage={canManage}
                    moderation={moderation}
                    onJoin={() => voiceChat.join({ serverId, serverName: server.name, channelId: channel.id, channelName: channel.name, e2ee: channel.e2ee })}
                    onRename={() => setDialog({ kind: "rename", channel })}
                    onDelete={() => setDialog({ kind: "delete", channel })}
                  />
                ))}
              </ul>
            </section>
          );
        })}
        {notificationPermission === "default" && (
          <button type="button" className="secondary notify" onClick={requestNotifications}>
            Activar notificaciones de menciones
          </button>
        )}
      </aside>

      <main className="content">
        <header className="content-header">
          <h2>{showStage ? "Transmisiones" : current ? `# ${current.name}` : "Sin canales de texto"}</h2>
          {inCall && (
            <div className="view-switch" role="group" aria-label="Vista principal">
              <button type="button" className="secondary" aria-pressed={!showStage} onClick={voiceChat.closeStage}>Chat</button>
              <button type="button" className="secondary" aria-pressed={showStage} onClick={voiceChat.openStage}>
                Transmisiones{voiceChat.session && voiceChat.session.streams.length > 0 ? ` (${voiceChat.session.streams.length})` : ""}
              </button>
            </div>
          )}
        </header>
        {showStage ? (
          <StreamStage />
        ) : current && !members.loading ? (
          <ChatChannel
            key={current.id}
            serverId={serverId}
            channel={current}
            members={knownMembers}
            canModerate={canManage}
          />
        ) : (
          <div className="placeholder">
            <p>{current ? "Cargando…" : "Crea un canal de texto para empezar a chatear."}</p>
          </div>
        )}
      </main>

      <aside className="members-panel" aria-label="Miembros">
        <h2>Miembros{members.data ? ` (${members.data.length})` : ""}</h2>
        <Alert message={members.error?.message} />
        {members.data && <MemberList members={members.data} actor={actor} onAction={setMemberAction} />}
      </aside>

      {memberAction && (
        <MemberModerationDialog
          serverId={serverId}
          action={memberAction}
          onClose={() => setMemberAction(null)}
          onDone={({ member }) => members.setData((previous) => (previous ?? []).filter((m) => m.userId !== member.userId))}
        />
      )}
      {dialog?.kind === "create" && (
        <NameDialog
          title="Crear canal"
          label="Nombre del canal"
          submitLabel="Crear"
          withType
          withE2ee={{ initial: false }}
          initialType={dialog.type}
          onClose={() => setDialog(null)}
          onSubmit={async (name, type, e2ee) => {
            const created = await channelsApi.create(serverId, name, type, type === "Voice" ? e2ee : undefined);
            // El evento ChannelCreated puede llegar antes que esta respuesta: no se duplica.
            channels.setData((previous) => ((previous ?? []).some((c) => c.id === created.id) ? previous : [...(previous ?? []), created]));
          }}
        />
      )}
      {dialog?.kind === "rename" && (
        <NameDialog
          title="Renombrar canal"
          label="Nuevo nombre"
          submitLabel="Guardar"
          initialName={dialog.channel.name}
          initialType={dialog.channel.type}
          withE2ee={dialog.channel.type === "Voice" ? { initial: dialog.channel.e2ee, warnOnChange: true } : undefined}
          onClose={() => setDialog(null)}
          onSubmit={async (name, _type, e2ee) => {
            const updated = await channelsApi.rename(serverId, dialog.channel.id, name, dialog.channel.type === "Voice" ? e2ee : undefined);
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
