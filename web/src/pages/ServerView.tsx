import { useEffect, useMemo, useRef, useState } from "react";
import { Link, Navigate, useNavigate, useParams } from "react-router-dom";
import { channelsApi, membersApi } from "../api/client";
import { hasRole, type Channel, type ChannelType, type Role } from "../api/types";
import { ChatChannel } from "../chat/ChatChannel";
import { useUnread } from "../chat/UnreadContext";
import { sortMembers } from "../chat/members";
import { formatCount } from "../chat/unread";
import { Alert } from "../components/Alert";
import { Avatar } from "../components/Avatar";
import { SettingsIcon, SpeakerIcon } from "../components/icons";
import { ConfirmDialog, NameDialog } from "../components/Dialogs";
import { useLoad } from "../hooks";
import { useRealtime, useRealtimeEvent } from "../realtime/RealtimeContext";
import { useAuth } from "../auth/AuthContext";
import { MemberModerationDialog, type MemberModerationAction } from "../moderation/MemberModerationDialog";
import { useVoice } from "../voice/VoiceContext";
import { VoiceParticipants, type VoiceModeration } from "../voice/VoiceParticipants";
import { StreamStage } from "../voice/StreamStage";
import { useVoiceDockSlot } from "../voice/VoiceDock";
import { LockIcon } from "../voice/icons";
import { participantsOf } from "../voice/state";
import { ROLE_LABEL } from "./labels";
import { MembersDrawer } from "./MembersDrawer";
import { MEMBERS_DRAWER_ID, useMembersOpen } from "./membersOpen";
import { useServers } from "./ServersContext";

/** Nombre y avatar actuales de un usuario según la lista de miembros. */
type Profiles = (userId: string) => { displayName: string; avatarId: string | null } | undefined;

type Dialog =
  | { kind: "create"; type: ChannelType }
  | { kind: "rename"; channel: Channel }
  | { kind: "delete"; channel: Channel };

function ChannelRow({ channel, serverName, selected, joined, unread, mentions, canManage, moderation, profileOf, onJoin, onRename, onDelete }: {
  channel: Channel;
  serverName: string;
  selected: boolean;
  /** Estás conectado (o conectándote) a este canal de voz. */
  joined: boolean;
  unread: number;
  mentions: number;
  canManage: boolean;
  moderation?: VoiceModeration;
  profileOf: Profiles;
  onJoin: () => void;
  onRename: () => void;
  onDelete: () => void;
}) {
  const voice = channel.type === "Voice";
  return (
    <li className={`channel-row${voice ? " voice-row" : ""}${canManage ? " has-actions" : ""}`}>
      {voice ? (
        <VoiceChannelButton channel={channel} serverName={serverName} joined={joined} onJoin={onJoin} moderation={moderation} profileOf={profileOf} />
      ) : (
        <Link
          className={`channel${selected ? " active" : ""}${unread > 0 ? " unread" : ""}`}
          aria-current={selected ? "page" : undefined}
          to={`/servers/${channel.serverId}/channels/${channel.id}`}
        >
          <span className="channel-prefix" aria-hidden="true">#</span>
          <span className="visually-hidden">Canal de texto </span>
          <span className="channel-name">{channel.name}</span>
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

/** Sala de voz como tarjeta: la cabecera es el único botón (entra en la sala); debajo, quién está dentro (también si tú no lo estás). */
function VoiceChannelButton({ channel, serverName, joined, onJoin, moderation, profileOf }: { channel: Channel; serverName: string; joined: boolean; onJoin: () => void; moderation?: VoiceModeration; profileOf: Profiles }) {
  const { user } = useAuth();
  const { states, session, watchFrom } = useVoice();
  const speaking = useMemo(() => new Set(session?.channelId === channel.id ? session.speaking : []), [session, channel.id]);
  const participants = participantsOf(states, channel.id);
  return (
    <div className={`voice-room${joined ? " joined" : ""}`}>
      <button type="button" className="voice-room-head ghost" aria-current={joined ? "true" : undefined} onClick={onJoin}>
        <SpeakerIcon className="voice-room-icon" />
        <span className="visually-hidden">Canal de voz </span>
        <span className="voice-room-name">{channel.name}</span>
        {channel.e2ee && <LockIcon label="Cifrado de extremo a extremo (hace falta la contraseña del canal)" />}
        <span className="voice-room-count" aria-hidden="true">{participants.length}</span>
      </button>
      <VoiceParticipants channelName={channel.name} participants={participants} speaking={speaking} currentUserId={user?.id} moderation={moderation} profileOf={profileOf}
        encryption={session?.channelId === channel.id && session.e2ee ? session.encryption : undefined}
        onWatch={(userId) => watchFrom({ serverId: channel.serverId, serverName, channelId: channel.id, channelName: channel.name, e2ee: channel.e2ee }, userId)}
      />
      {participants.length === 0 && <p className="voice-room-empty">Sala vacía · toca para entrar</p>}
    </div>
  );
}

/** Perfil al pie de la barra lateral: avatar con presencia, nombre y rol en este servidor. */
function SidebarProfile({ userId, avatarId, name, role }: { userId: string; avatarId: string | null; name: string; role: Role }) {
  return (
    <div className="sidebar-profile">
      <Avatar className="profile-avatar" userId={userId} avatarId={avatarId} name={name}>
        <span className="profile-presence" />
      </Avatar>
      <span className="profile-text">
        <span className="profile-name">{name}</span>
        <span className={`profile-role${role === "Owner" ? " role-owner" : ""}`}>{ROLE_LABEL[role]}</span>
      </span>
    </div>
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
  const [membersOpen, setMembersOpen] = useMembersOpen();
  const membersButton = useRef<HTMLButtonElement>(null);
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
  // El nombre y el avatar cambian en vivo; el evento solo llega a quienes comparten servidor con el usuario.
  useRealtimeEvent("UserUpdated", (e) => {
    members.setData((prev) => (prev ?? []).map((m) => (m.userId === e.userId ? { ...m, displayName: e.displayName, avatarId: e.avatarId } : m)));
  });
  useRealtimeEvent("PresenceChanged", (e) => {
    members.setData((prev) => (prev ?? []).map((m) => (m.userId === e.userId ? { ...m, online: e.online } : m)));
  });

  const setDockSlot = useVoiceDockSlot();
  const memberList = members.data;
  const knownMembers = useMemo(() => memberList ?? [], [memberList]);

  if (!server) return <Navigate to="/" replace />;

  const canManage = hasRole(server.role, "Admin");
  const actor = { id: user?.id, role: server.role };
  const roles = new Map(knownMembers.map((m) => [m.userId, m.role]));
  const profiles = new Map(knownMembers.map((m) => [m.userId, { displayName: m.displayName, avatarId: m.avatarId }]));
  const profileOf: Profiles = (userId) => profiles.get(userId);
  const moderation: VoiceModeration | undefined = canManage ? { serverId, actor, roleOf: (userId) => roles.get(userId) } : undefined;
  const onlineCount = knownMembers.filter((m) => m.online).length;
  const memberSummary = `${knownMembers.length} ${knownMembers.length === 1 ? "miembro" : "miembros"} · ${onlineCount} en línea`;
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
          <div className="sidebar-title">
            <h1 title={server.name}>{server.name}</h1>
            {members.data && <p className="sidebar-meta">{memberSummary}</p>}
          </div>
          <Link to={`/servers/${server.id}/settings`} className="icon-link" aria-label="Ajustes" title="Ajustes">
            <SettingsIcon />
          </Link>
        </header>
        <div className="sidebar-body">
          <Alert message={channels.error?.message} />
          {(["Texto", "Voz"] as const).map((label) => {
            const group = label === "Texto" ? text : voice;
            const type = label === "Texto" ? "Text" : "Voice";
            return (
              <section key={label} aria-label={`Canales de ${label.toLowerCase()}`}>
                <div className="group-header">
                  <h2>{label === "Texto" ? "Canales" : "Salas de voz"}</h2>
                  {canManage && (
                    <button type="button" className="group-add ghost" aria-label={`Crear canal de ${label.toLowerCase()}`} title={`Crear canal de ${label.toLowerCase()}`} onClick={() => setDialog({ kind: "create", type })}>
                      +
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
                      profileOf={profileOf}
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
        </div>
        {/* Destino del portal de la tarjeta de voz (ver VoiceDock). */}
        <div className="voice-dock-slot" ref={setDockSlot} />
        {user && <SidebarProfile userId={user.id} avatarId={user.avatarId} name={user.displayName} role={server.role} />}
      </aside>

      <main className="content">
        <header className="content-header">
          <h2 className="content-title">
            {showStage ? "Transmisiones" : current ? <><span className="content-hash" aria-hidden="true">#</span>{current.name}</> : "Sin canales de texto"}
          </h2>
          {inCall && (
            <div className="view-switch" role="group" aria-label="Vista principal">
              <button type="button" className="secondary" aria-pressed={!showStage} onClick={voiceChat.closeStage}>Chat</button>
              <button type="button" className="secondary" aria-pressed={showStage} onClick={voiceChat.openStage}>
                Transmisiones{voiceChat.session && voiceChat.session.streams.length > 0 ? ` (${voiceChat.session.streams.length})` : ""}
              </button>
            </div>
          )}
          {/* Siempre visible: solo está deshabilitado mientras carga sin datos (primera carga o cambio de servidor), sin «(0)». Con error se puede abrir el cajón, que muestra el aviso; con el cajón abierto sigue activo para cerrarlo. */}
          <button
            ref={membersButton}
            type="button"
            className={`members-toggle ghost${membersOpen ? " open" : ""}`}
            aria-label={`${membersOpen ? "Ocultar" : "Mostrar"} miembros${memberList ? ` (${knownMembers.length})` : ""}`}
            title={`${membersOpen ? "Ocultar" : "Mostrar"} miembros`}
            aria-expanded={membersOpen}
            aria-controls={MEMBERS_DRAWER_ID}
            disabled={members.loading && !memberList && !membersOpen}
            onClick={() => setMembersOpen(!membersOpen)}
          >
            <span className="avatar-stack" aria-hidden="true">
              {sortMembers(knownMembers).slice(0, 3).map((m) => (
                <Avatar key={m.userId} className={`stack-avatar${m.online ? "" : " offline"}`} userId={m.userId} avatarId={m.avatarId} name={m.displayName} />
              ))}
            </span>
            <span className="members-toggle-count" aria-hidden="true">{memberList ? knownMembers.length : members.loading ? "…" : "!"}</span>
          </button>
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

      {membersOpen && (
        <MembersDrawer
          members={members.data}
          error={members.error?.message}
          actor={actor}
          onAction={setMemberAction}
          onClose={() => setMembersOpen(false)}
          returnFocus={membersButton}
        />
      )}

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
