import { cleanup, render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, describe, expect, it, vi } from "vitest";
import { VoicePanel } from "./VoicePanel";
import { VoiceDockProvider, useVoiceDockSlot } from "./VoiceDock";

const session = {
  serverId: "s1", serverName: "Servidor ficticio", channelId: "c1", channelName: "Sala ficticia", e2ee: false,
  status: "connected", muted: false, deafened: false, listenOnly: false, audioBlocked: false, notice: null, error: null,
  canRetry: true, speaking: [], inputs: [], outputs: [], inputId: "", outputId: "", streams: [], watching: null,
  screenSharing: false, screenPending: false, screenNotice: null, micBlocked: false, screenAllowed: true,
  encryption: {}, pushToTalk: false, transmitting: false,
};
const noop = vi.fn();

vi.mock("./VoiceContext", () => ({
  useVoice: () => ({
    session, states: {}, leave: noop, retry: noop, changePassword: noop, toggleMute: noop, toggleDeafen: noop,
    toggleScreenShare: noop, openStage: noop, startAudio: noop, setDevice: noop,
  }),
}));
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ user: { id: "u1", displayName: "Usuario Ficticio" } }) }));

afterEach(cleanup);

function Slot() {
  return <div data-testid="slot" ref={useVoiceDockSlot()} />;
}

function renderApp(withSlot: boolean) {
  return render(
    <MemoryRouter>
      <VoiceDockProvider>
        {withSlot && <Slot />}
        <div className="app-main" data-testid="main"><VoicePanel /></div>
      </VoiceDockProvider>
    </MemoryRouter>,
  );
}

describe("VoicePanel y su ranura en la barra lateral", () => {
  it("con ranura registrada se pinta en ella y solo una vez", () => {
    renderApp(true);
    const slot = screen.getByTestId("slot");
    expect(screen.getAllByRole("region", { name: "Conexión de voz" })).toHaveLength(1);
    expect(within(slot).getByRole("region", { name: "Conexión de voz" })).toBeTruthy();
    expect(within(screen.getByTestId("main")).queryByRole("region", { name: "Conexión de voz" })).toBeNull();
  });

  it("sin ranura se pinta en .app-main y solo una vez", () => {
    renderApp(false);
    expect(screen.getAllByRole("region", { name: "Conexión de voz" })).toHaveLength(1);
    expect(within(screen.getByTestId("main")).getByRole("region", { name: "Conexión de voz" })).toBeTruthy();
  });

  it("los botones de icono conservan su nombre accesible y su title", () => {
    renderApp(false);
    for (const name of ["Silenciar", "Ensordecer", "Desconectar"]) {
      const button = screen.getByRole("button", { name });
      expect(button.getAttribute("title")).toBe(name);
      expect(button.querySelector("svg")?.getAttribute("aria-hidden")).toBe("true");
    }
  });
});
