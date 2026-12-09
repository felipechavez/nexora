import { Navigate, Route, Routes } from "react-router-dom";
import { AccountSection } from "./account/AccountSection";
import { DangerZoneSection } from "./account/DangerZoneSection";
import { NotificationsSection } from "./account/NotificationsSection";
import { SessionsSection } from "./account/SessionsSection";
import { VoiceSection } from "./account/VoiceSection";
import { DesktopSection } from "./desktop/DesktopSection";
import { isDesktop } from "./desktop";
import { AppLayout } from "./pages/AppLayout";
import { InvitePage, LoginPage, RegisterPage } from "./pages/AuthPages";
import { HomePage } from "./pages/HomePage";
import { ServerView } from "./pages/ServerView";
import { SettingsPage } from "./pages/SettingsPage";
import { UserSettingsPage } from "./pages/UserSettingsPage";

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
        <Route path="/settings" element={<UserSettingsPage />}>
          <Route index element={<Navigate to="account" replace />} />
          <Route path="account" element={<AccountSection />} />
          <Route path="voice" element={<VoiceSection />} />
          {isDesktop() && <Route path="desktop" element={<DesktopSection />} />}
          <Route path="notifications" element={<NotificationsSection />} />
          <Route path="sessions" element={<SessionsSection />} />
          <Route path="danger" element={<DangerZoneSection />} />
        </Route>
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
}
