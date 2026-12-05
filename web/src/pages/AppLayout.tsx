import { useMemo, useState } from "react";
import { Navigate, NavLink, Outlet, useLocation, useNavigate } from "react-router-dom";
import { serversApi } from "../api/client";
import type { Server } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { Alert } from "../components/Alert";
import { NameDialog } from "../components/Dialogs";
import { useLoad } from "../hooks";
import { ServersContext, type ServersValue } from "./ServersContext";

/** Ruta protegida: sin sesión redirige a /login; con sesión monta la carcasa. */
export function AppLayout() {
  const { status } = useAuth();
  const location = useLocation();
  if (status === "loading") return <p className="splash" role="status">Cargando…</p>;
  if (status === "anonymous") return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  return <Shell />;
}

/** Carcasa de la app autenticada: columna de servidores y contenido de la ruta. */
function Shell() {
  const { user, logout } = useAuth();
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

  return (
    <ServersContext value={value}>
      <div className="app">
        <nav className="rail" aria-label="Servidores">
          <NavLink to="/" end className="rail-item home" aria-label="Inicio" title="Inicio">N</NavLink>
          <ul>
            {value.servers.map((server) => (
              <li key={server.id}>
                <NavLink to={`/servers/${server.id}`} className="rail-item" aria-label={server.name} title={server.name}>
                  {server.name.trim().charAt(0).toUpperCase()}
                </NavLink>
              </li>
            ))}
          </ul>
          <button type="button" className="rail-item add" aria-label="Crear servidor" title="Crear servidor" onClick={() => setCreating(true)}>+</button>
          <div className="rail-user">
            <span className="avatar" title={user?.displayName} aria-hidden="true">{user?.displayName.charAt(0).toUpperCase()}</span>
            <span className="visually-hidden">Sesión de {user?.displayName}</span>
            <button
              type="button"
              className="link"
              onClick={() => {
                setLogoutError(null);
                logout().catch(() => setLogoutError("No se pudo cerrar la sesión. Inténtalo de nuevo."));
              }}
            >
              Salir
            </button>
            <Alert message={logoutError} />
          </div>
        </nav>
        <div className="app-main">
          {list.loading ? <p className="splash" role="status">Cargando…</p> : list.error ? <Alert message={list.error.message} /> : <Outlet />}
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
    </ServersContext>
  );
}
