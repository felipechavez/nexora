import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { VoiceParticipant } from "../api/types";
import { VoiceParticipants } from "./VoiceParticipants";

vi.mock("../api/client", () => ({
  moderationApi: { mute: vi.fn(), unmute: vi.fn(), disconnect: vi.fn(), stopScreen: vi.fn() },
  accountApi: { avatarUrl: vi.fn() },
}));

afterEach(cleanup);

const participant = (over: Partial<VoiceParticipant> = {}): VoiceParticipant => ({
  userId: "u2", displayName: "Nombre Viejo", selfMute: false, selfDeaf: false, screenSharing: true, serverMuted: false, ...over,
});

function renderList(profileOf?: (id: string) => { displayName: string; avatarId: string | null } | undefined) {
  return render(
    <VoiceParticipants
      channelName="General"
      participants={[participant()]}
      speaking={new Set()}
      currentUserId="u1"
      onWatch={vi.fn()}
      moderation={{ serverId: "s1", actor: { id: "u1", role: "Owner" }, roleOf: () => "Member" }}
      encryption={{ u2: "encrypted" }}
      profileOf={profileOf}
    />,
  );
}

describe("VoiceParticipants: perfil desde los miembros", () => {
  it("tras un renombrado usa el nombre de los miembros en el texto y en los aria-label, no el del estado de voz", () => {
    const { container } = renderList(() => ({ displayName: "Nombre Nuevo", avatarId: null }));
    expect(screen.getByText("Nombre Nuevo")).toBeTruthy();
    expect(screen.queryByText("Nombre Viejo")).toBeNull();
    expect(screen.getByRole("button", { name: "Ver la transmisión de Nombre Nuevo" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Silenciar a Nombre Nuevo en el servidor" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Desconectar a Nombre Nuevo de la voz" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Cortar la pantalla de Nombre Nuevo" })).toBeTruthy();
    expect(screen.getByRole("group", { name: "Moderar a Nombre Nuevo" })).toBeTruthy();
    expect(screen.getByRole("img", { name: "Cifrado de extremo a extremo con Nombre Nuevo" })).toBeTruthy();
    expect(container.querySelector(".avatar")?.textContent).toBe("N");
  });

  it("si el usuario no está en los miembros se usa el nombre del estado de voz", () => {
    renderList(() => undefined);
    expect(screen.getByText("Nombre Viejo")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Ver la transmisión de Nombre Viejo" })).toBeTruthy();
  });

  it("sin profileOf se comporta como antes", () => {
    renderList();
    expect(screen.getByText("Nombre Viejo")).toBeTruthy();
  });
});
