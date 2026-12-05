import { Navigate, Route, Routes } from "react-router-dom";
import { AppLayout } from "./pages/AppLayout";
import { InvitePage, LoginPage, RegisterPage } from "./pages/AuthPages";
import { HomePage } from "./pages/HomePage";
import { ServerView } from "./pages/ServerView";
import { SettingsPage } from "./pages/SettingsPage";

export function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/register" element={<RegisterPage />} />
      <Route path="/invite/:code" element={<InvitePage />} />
      <Route element={<AppLayout />}>
        <Route index element={<HomePage />} />
        <Route path="/servers/:serverId" element={<ServerView />} />
        <Route path="/servers/:serverId/channels/:channelId" element={<ServerView />} />
        <Route path="/servers/:serverId/settings" element={<SettingsPage />} />
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
