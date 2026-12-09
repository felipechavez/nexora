// @vitest-environment node
import { createServer, type IncomingMessage, type Server, type ServerResponse } from "node:http";
import type { AddressInfo } from "node:net";
import { afterEach, beforeEach, describe, expect, it, vi, type Mock } from "vitest";
import { onSessionLost, resetSessionForTests, setAccessToken } from "../api/session";
import { RealtimeClient } from "./client";
import { createHubConnection } from "./hub";

/**
 * Pruebas con una HubConnection REAL de @microsoft/signalr contra un servidor HTTP local que habla long polling.
 * Reproducen el error tal como lo produce la librería: la negociación 401 llega como FailedToNegotiateWithServerError
 * (solo texto, sin statusCode). Se usa long polling porque Node no trae servidor WebSocket y no se añaden dependencias.
 */
const RS = "\u001e";

interface FakeServer {
  url: string;
  /** Tokens que acepta la negociación. */
  valid: Set<string>;
  negotiations: Array<string | undefined>;
  /** Cierra la conexión abierta como hace el servidor al cambiar el stamp (204 en el sondeo). */
  abort: () => void;
  close: () => Promise<void>;
}

async function startServer(valid: string[]): Promise<FakeServer> {
  const state = { valid: new Set(valid), negotiations: [] as Array<string | undefined> };
  let outbox: string[] = [];
  let held: ServerResponse | null = null;
  let polls = 0;
  let abortNext = false;
  const flush = () => {
    if (held && outbox.length > 0) {
      held.writeHead(200, { "Content-Type": "text/plain" }).end(outbox.join(""));
      outbox = [];
      held = null;
    }
  };
  const server: Server = createServer((req: IncomingMessage, res: ServerResponse) => {
    const url = new URL(req.url ?? "/", "http://localhost");
    if (req.method === "POST" && url.pathname.endsWith("/negotiate")) {
      const auth = req.headers.authorization?.replace("Bearer ", "");
      state.negotiations.push(auth);
      if (!auth || !state.valid.has(auth)) {
        res.writeHead(401, { "Content-Type": "application/json" }).end(JSON.stringify({ title: "No autorizado" }));
        return;
      }
      res.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify({
        negotiateVersion: 1, connectionId: "c1", connectionToken: "t1",
        availableTransports: [{ transport: "LongPolling", transferFormats: ["Text"] }],
      }));
      return;
    }
    if (req.method === "GET") {
      polls++;
      if (abortNext) { abortNext = false; polls = 0; res.writeHead(204).end(); return; }
      if (polls === 1) { res.writeHead(200).end(); return; } // el primer sondeo confirma la conexión
      held = res;
      flush();
      return;
    }
    if (req.method === "DELETE") { res.writeHead(202).end(); return; }
    // POST con el handshake: se responde con el handshake y un evento Ready.
    req.resume();
    req.on("end", () => {
      res.writeHead(200).end();
      outbox.push(`{}${RS}${JSON.stringify({ type: 1, target: "Ready", arguments: [{ serverIds: [] }] })}${RS}`);
      flush();
    });
  });
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address() as AddressInfo;
  return {
    url: `http://127.0.0.1:${port}/hubs/chat`,
    valid: state.valid,
    negotiations: state.negotiations,
    abort: () => {
      outbox = [];
      // Si el cliente aún no ha vuelto a sondear, el 204 se da en el próximo sondeo.
      if (held) { polls = 0; held.writeHead(204).end(); held = null; } else abortNext = true;
    },
    close: () => new Promise<void>((resolve) => { server.closeAllConnections(); server.close(() => resolve()); }),
  };
}

const until = async (condition: () => boolean, timeoutMs = 10_000) => {
  const start = Date.now();
  while (!condition()) {
    if (Date.now() - start > timeoutMs) throw new Error("tiempo agotado esperando la condición");
    await new Promise((r) => setTimeout(r, 10));
  }
};

describe("HubConnection real: 401 al negociar", () => {
  let server: FakeServer;
  let client: RealtimeClient;
  let refreshes: number;
  let lost: Mock<() => void>;
  const realFetch = globalThis.fetch;

  beforeEach(() => {
    resetSessionForTests();
    refreshes = 0;
    lost = vi.fn();
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) !== "/api/auth/refresh") return realFetch(input, init);
      refreshes++;
      return Promise.resolve(new Response(JSON.stringify({ accessToken: "nuevo", expiresIn: 900, user: {} }), { status: 200 }));
    });
    setAccessToken("viejo");
    // Como la app: al perder la sesión se desmonta la carcasa y se detiene el cliente.
    onSessionLost(() => { lost(); client.stop(); });
  });
  afterEach(async () => {
    client.stop();
    await server.close();
    vi.unstubAllGlobals();
  });

  const startClient = () => {
    client = new RealtimeClient(() => createHubConnection(server.url));
    client.start();
  };

  it("un 401 con el token viejo fuerza un refresh y reconecta con el token nuevo", async () => {
    server = await startServer(["nuevo"]);
    startClient();
    await until(() => client.getState().ready);
    expect(refreshes).toBe(1);
    expect(server.negotiations).toEqual(["viejo", "nuevo"]);
    expect(lost).not.toHaveBeenCalled();
  });

  it("si tras refrescar vuelve a dar 401, la sesión se da por perdida sin bucle", async () => {
    server = await startServer([]);
    startClient();
    await until(() => lost.mock.calls.length > 0);
    await new Promise((r) => setTimeout(r, 300));
    expect(lost).toHaveBeenCalledTimes(1);
    expect(refreshes).toBe(1);
    expect(server.negotiations).toEqual(["viejo", "nuevo"]);
  });

  it("reconexión automática: el servidor cierra la conexión, la negociación da 401 y se refresca una sola vez", async () => {
    server = await startServer(["viejo"]);
    startClient();
    await until(() => client.getState().ready);
    // El stamp cambia: el token en memoria deja de valer y el servidor aborta la conexión.
    server.valid.clear();
    server.valid.add("nuevo");
    server.abort();

    await until(() => refreshes === 1 && server.negotiations.length >= 3 && client.getState().ready);
    expect(server.negotiations.slice(0, 3)).toEqual(["viejo", "viejo", "nuevo"]);
    expect(lost).not.toHaveBeenCalled();
  }, 20_000);

  it("reconexión automática: si el 401 persiste tras refrescar, la política se rinde y cierra la sesión", async () => {
    server = await startServer(["viejo"]);
    startClient();
    await until(() => client.getState().ready);
    server.valid.clear();
    server.abort();

    await until(() => lost.mock.calls.length > 0, 15_000);
    expect(lost).toHaveBeenCalledTimes(1);
    expect(refreshes).toBe(1);
  }, 20_000);
});
