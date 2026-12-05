import { Navigate } from "react-router-dom";
import { useAuth } from "../auth/AuthContext";
import { useServers } from "./ServersContext";

export function HomePage() {
  const { servers } = useServers();
  const { user } = useAuth();
  const first = servers[0];
  if (first) return <Navigate to={`/servers/${first.id}`} replace />;
  return (
    <section className="empty-state">
      <h1>Hola, {user?.displayName}</h1>
      <p>Todavía no perteneces a ningún servidor. Crea uno con el botón «+» o abre un enlace de invitación.</p>
    </section>
  );
}
