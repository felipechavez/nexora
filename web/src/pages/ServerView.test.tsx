import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { channelsApi, membersApi } from "../api/client";
import type { Channel, Member, VoiceChannelSnapshot } from "../api/types";
import { clearAvatarCache } from "../profile/avatarCache";
import { ServerView } from "./ServerView";

const handlers = new Map<string, (payload: never) => void>();
let voiceStates: Record<string, VoiceChannelSnapshot> = {};

vi.mock("../api/client", () => ({
  channelsApi: { list: vi.fn() },
  membersApi: { list: vi.fn() },
  accountApi: { avatarUrl: vi.fn(async () => ({ url: "https://s3.example.com/ana.webp", expiresAt: new Date(Date.now() + 3_600_000).toISOString() })) },
  moderationApi: {},
}));
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ user: { id: "u1", displayName: "Ana", email: "ana@example.com", avatarId: null } }) }));
vi.mock("../realtime/RealtimeContext", () => ({
  useRealtime: () => ({ ready: true, client: null }),
  useRealtimeEvent: (name: string, handler: (payload: never) => void) => { handlers.set(name, handler); },
}));
vi.mock("../chat/UnreadContext", () => ({
  useUnread: () => ({ unread: {}, refreshServer: vi.fn(), notificationPermission: "granted", requestNotifications: vi.fn() }),
}));
vi.mock("../voice/VoiceContext", () => ({
  useVoice: () => ({
    states: voiceStates, session: null, stageOpen: false, watchFrom: vi.fn(), loadServer: vi.fn(), updateNames: vi.fn(),
    join: vi.fn(), openStage: vi.fn(), closeStage: vi.fn(),
  }),
}));
vi.mock("../voice/VoiceDock", () => ({ useVoiceDockSlot: () => vi.fn() }));
vi.mock("../voice/StreamStage", () => ({ StreamStage: () => null }));
vi.mock("../chat/ChatChannel", () => ({ ChatChannel: () => <p>chat</p> }));
vi.mock("./ServersContext", () => ({ useServers: () => ({ servers: [{ id: "s1", name: "Servidor Ficticio", createdAt: "2026-01-01T00:00:00Z", role: "Owner" }] }) }));

const channels: Channel[] = [
  { id: "c1", serverId: "s1", name: "general", type: "Text", e2ee: false } as Channel,
  { id: "v1", serverId: "s1", name: "sala", type: "Voice", e2ee: false } as Channel,
];
const member = (userId: string, displayName: string, avatarId: string | null = null): Member => ({
  userId, displayName, avatarId, role: "Member", joinedAt: "2026-01-01T00:00:00Z", online: true,
});

beforeEach(() => {
  handlers.clear();
  clearAvatarCache();
  localStorage.clear();
  vi.mocked(channelsApi.list).mockResolvedValue(channels);
  vi.mocked(membersApi.list).mockResolvedValue([member("u1", "Ana"), member("u2", "Luis")]);
  voiceStates = { v1: { channelId: "v1", version: 1, participants: [{ userId: "u2", displayName: "Luis", selfMute: false, selfDeaf: false, screenSharing: false, serverMuted: false }] } };
});
afterEach(cleanup);

function renderView() {
  return render(
    <MemoryRouter initialEntries={["/servers/s1"]}>
      <Routes><Route path="/servers/:serverId/*" element={<ServerView />} /></Routes>
    </MemoryRouter>,
  );
}

describe("ServerView: UserUpdated", () => {
  it("actualiza la fila del miembro (nombre y avatar) y la voz usa el nombre nuevo de los miembros", async () => {
    const { container } = renderView();
    await screen.findByText("chat");
    const voiceList = await screen.findByRole("list", { name: "Participantes en sala" });
    expect(within(voiceList).getByText("Luis")).toBeTruthy();
    expect(container.querySelector(".stack-avatar img")).toBeNull();

    act(() => handlers.get("UserUpdated")?.({ userId: "u2", displayName: "Luis Nuevo", avatarId: "a9" } as never));

    await waitFor(() => expect(within(voiceList).getByText("Luis Nuevo")).toBeTruthy());
    expect(screen.queryByText("Luis", { exact: true })).toBeNull();
    // El avatar nuevo llega a los miembros (pila de la cabecera y voz).
    await waitFor(() => expect(container.querySelectorAll("img.avatar-img").length).toBeGreaterThan(0));
  });

  it("un UserUpdated de alguien que no es miembro no cambia nada", async () => {
    renderView();
    const voiceList = await screen.findByRole("list", { name: "Participantes en sala" });
    act(() => handlers.get("UserUpdated")?.({ userId: "u9", displayName: "Extraño", avatarId: null } as never));
    expect(within(voiceList).getByText("Luis")).toBeTruthy();
    expect(screen.queryByText("Extraño")).toBeNull();
  });
});
