import { useMemo, useState } from "react";
import { Navigate, NavLink, Outlet, useLocation, useNavigate } from "react-router-dom";
import { serversApi } from "../api/client";
import type { Server } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { UnreadProvider, useUnread } from "../chat/UnreadContext";
import { formatCount, serverTotals } from "../chat/unread";
import { Alert } from "../components/Alert";
import { Avatar } from "../components/Avatar";
import { NameDialog } from "../components/Dialogs";
import { LogoutIcon } from "../components/icons";
import { useLoad } from "../hooks";
import { RealtimeProvider, useRealtime, useRealtimeEvent } from "../realtime/RealtimeContext";
import { VoicePanel } from "../voice/VoicePanel";
import { UpdateNotice } from "../desktop/UpdateNotice";
import { VoiceProvider } from "../voice/VoiceContext";
import { VoiceDockProvider } from "../voice/VoiceDock";
import { ServersContext, type ServersValue } from "./ServersContext";

/** Ruta protegida: sin sesión redirige a /login; con sesión monta la carcasa. */
export function AppLayout() {
  const { status } = useAuth();
  const location = useLocation();
  if (status === "loading") return <p className="splash" role="status">Cargando…</p>;
  if (status === "anonymous") return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  // La conexión de tiempo real vive mientras haya sesión: al cerrarla, esta carcasa se desmonta y la detiene.
  return (
    <RealtimeProvider>
      <Shell />
    </RealtimeProvider>
  );
}

/** Servidor en la columna de la izquierda, con su insignia de menciones (suma de todos sus canales). */
function RailServer({ server }: { server: Server }) {
  const { unread } = useUnread();
  const totals = serverTotals(unread, server.id);
  return (
    <li>
      <NavLink to={`/servers/${server.id}`} className={`rail-item${totals.unread > 0 ? " has-unread" : ""}`} aria-label={server.name} title={server.name}>
        {server.name.trim().charAt(0).toUpperCase()}
        {totals.unread > 0 && (
          <span className="visually-hidden">
            {totals.unread} sin leer{totals.mentions > 0 ? `, ${totals.mentions} menciones` : ""}
          </span>
        )}
        {totals.mentions > 0 && <span className="rail-badge" data-testid="server-mention-badge" aria-hidden="true">{formatCount(totals.mentions)}</span>}
      </NavLink>
    </li>
  );
}

/** Carcasa de la app autenticada: columna de servidores y contenido de la ruta. */
function Shell() {
  const { user, logout, updateUser } = useAuth();
  const { status } = useRealtime();
  const [notice, setNotice] = useState<string | null>(null);
  const navigate = useNavigate();
  const [creating, setCreating] = useState(false);
  const [logoutError, setLogoutError] = useState<string | null>(null);
  const list = useLoad(() => serversApi.list(), "servers");
  const { data, setData, reload } = list;

  const value = useMemo<ServersValue>(
    () => ({
      servers: data ?? [],
      refresh: reload,
      upsert: (server: Server) =>
        setData((previous) => {
          const rest = (previous ?? []).filter((s) => s.id !== server.id);
          return [...rest, server].sort((a, b) => a.name.localeCompare(b.name, "es"));
        }),
      remove: (serverId: string) => setData((previous) => (previous ?? []).filter((s) => s.id !== serverId)),
    }),
    [data, reload, setData],
  );

  const serversRef = value.servers;
  const leave = (serverId: string, text: (name: string) => string) => {
    const server = serversRef.find((s) => s.id === serverId);
    if (!server) return;
    value.remove(serverId);
    setNotice(text(server.name));
  };
  useRealtimeEvent("ServerDeleted", ({ serverId }) => leave(serverId, (name) => `Se ha borrado el servidor «${name}».`));
  useRealtimeEvent("MemberLeft", ({ serverId, userId, banned }) => {
    // La API solo envía este evento al propio usuario cuando lo expulsan (o lo vetan).
    if (userId === user?.id) {
      leave(serverId, (name) => (banned ? `Te han vetado de este servidor («${name}»).` : `Te han expulsado del servidor «${name}».`));
    }
  });
  useRealtimeEvent("MemberRoleChanged", ({ serverId, userId, role }) => {
    const server = serversRef.find((s) => s.id === serverId);
    if (server && userId === user?.id && server.role !== role) value.upsert({ ...server, role });
  });
  // El evento no lleva el correo: updateUser fusiona solo nombre y avatar. También llega a las otras pestañas del propio usuario.
  useRealtimeEvent("UserUpdated", ({ userId, displayName, avatarId }) => {
    if (userId === user?.id) updateUser({ displayName, avatarId });
  });
  // Tras una reconexión puede haber cambiado la lista de servidores (expulsiones, borrados).
  useRealtimeEvent("Ready", ({ reconnected }) => {
    if (reconnected) reload();
  });

  return (
    <ServersContext value={value}>
      <UnreadProvider servers={value.servers}>
        <VoiceProvider servers={value.servers} loaded={data !== null}>
          <VoiceDockProvider>
            <div className="app">
              <nav className="rail" aria-label="Servidores">
                <NavLink to="/" end className="rail-logo" aria-label="Inicio" title="Inicio">
                  <span className="rail-logo-mark" aria-hidden="true"><span>n</span></span>
                  <span className="rail-logo-label" aria-hidden="true">NEXORA</span>
                </NavLink>
                <ul>
                  {value.servers.map((server) => <RailServer key={server.id} server={server} />)}
                </ul>
                <button type="button" className="rail-item add" aria-label="Crear servidor" title="Crear servidor" onClick={() => setCreating(true)}>+</button>
                <div className="rail-user">
                  <NavLink to="/settings" className="rail-profile" aria-label="Configuración de usuario" title="Configuración de usuario">
                    {user && <Avatar className="avatar" userId={user.id} avatarId={user.avatarId} name={user.displayName} />}
                  </NavLink>
                  <span className="visually-hidden">Sesión de {user?.displayName}</span>
                  <button
                    type="button"
                    className="rail-logout"
                    aria-label="Salir"
                    title="Salir"
                    onClick={() => {
                      setLogoutError(null);
                      logout().catch(() => setLogoutError("No se pudo cerrar la sesión. Inténtalo de nuevo."));
                    }}
                  >
                    <LogoutIcon />
                  </button>
                  <Alert message={logoutError} />
                </div>
              </nav>
              <div className="app-main">
                {/* Avisos en flujo, encima del contenido: así empujan la cabecera del canal en vez de taparla. */}
                <UpdateNotice />
                {status === "reconnecting" && <p className="connection-status" role="status">Reconectando…</p>}
                {notice && (
                  <div className="notice" role="status">
                    <span>{notice}</span>
                    <button type="button" className="icon" onClick={() => setNotice(null)} aria-label="Cerrar aviso">Cerrar</button>
                  </div>
                )}
                <div className="app-content">
                  {list.loading ? <p className="splash" role="status">Cargando…</p> : list.error ? <Alert message={list.error.message} /> : <Outlet />}
                </div>
                <VoicePanel />
              </div>
              {creating && (
                <NameDialog
                  title="Crear servidor"
                  label="Nombre del servidor"
                  submitLabel="Crear"
                  onClose={() => setCreating(false)}
                  onSubmit={async (name) => {
                    const server = await serversApi.create(name);
                    value.upsert(server);
                    void navigate(`/servers/${server.id}`);
                  }}
                />
              )}
            </div>
          </VoiceDockProvider>
        </VoiceProvider>
      </UnreadProvider>
    </ServersContext>
  );
}
