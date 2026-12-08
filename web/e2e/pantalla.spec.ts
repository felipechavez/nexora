import { mkdirSync } from "node:fs";
import { join } from "node:path";
import {
  CAPTURAS_DIR, crearCanalDeVoz, crearInvitacion, crearServidor, crearUsuario, expect, expulsarMiembro, sufijo, test,
  type Sesion, type Usuario, type ServidorCreado,
} from "./support";
import type { Page } from "@playwright/test";

// Pantalla compartida de la Fase 4 contra la API y LiveKit reales.
//
// getDisplayMedia: en el Chromium de Playwright (1.65.2) funciona sin diálogo con los flags que ya usa la voz
// (`--use-fake-ui-for-media-stream`, ver playwright.config.ts): captura la pestaña de verdad, con audio. Se probaron también
// `--auto-accept-this-tab-capture` y `--auto-select-desktop-capture-source`, que dan el mismo resultado, así que no se añaden.
// Una pestaña estática casi no produce fotogramas: la página que comparte lleva un cuadrado animado (`animar`).
// Las esperas son siempre sobre el estado visible (expect / poll), nunca tiempos fijos.
test.describe.configure({ timeout: 120_000 });

type NuevaSesion = (opciones?: { inviteCode?: string; prefijo?: string }) => Promise<Sesion>;

const panel = (page: Page) => page.getByRole("region", { name: "Conexión de voz" });
const estado = (page: Page) => panel(page).locator(".voice-status");
const barra = (page: Page) => page.getByRole("complementary", { name: "Canales" });
const escenarioVista = (page: Page) => page.getByRole("region", { name: "Transmisiones de la sala" });
const video = (page: Page) => page.getByTestId("stream-video");
const botonCompartir = (page: Page) => panel(page).getByRole("button", { name: /^(Compartir pantalla|Dejar de compartir)$/ });
const botonCanal = (page: Page, nombre: string) => barra(page).getByRole("button", { name: `Canal de voz ${nombre}` });
const participantes = (page: Page, canal: string) =>
  barra(page).getByRole("list", { name: `Participantes en ${canal}` }).getByTestId("voice-participant");
const fila = (page: Page, canal: string, sesion: Sesion) => participantes(page, canal).filter({ hasText: sesion.cuenta.displayName });
const verEnLista = (page: Page, sesion: Sesion) => barra(page).getByRole("button", { name: `Ver la transmisión de ${sesion.cuenta.displayName}` });
const audiosRemotos = (page: Page) => page.locator("[data-voice-audio] audio");

interface Escenario {
  dueno: Usuario;
  servidor: ServidorCreado;
  canal: { id: string; name: string };
  miembros: Sesion[];
}

async function escenario(nuevaSesion: NuevaSesion, request: Parameters<typeof crearUsuario>[0], n: number): Promise<Escenario> {
  const dueno = await crearUsuario(request, undefined, "dueno");
  const servidor = await crearServidor(request, dueno, `Pantalla ${sufijo()}`);
  const invitacion = await crearInvitacion(request, dueno, servidor.id);
  const canal = await crearCanalDeVoz(request, dueno, servidor.id, `sala-${sufijo()}`);
  const miembros: Sesion[] = [];
  for (let i = 0; i < n; i++) miembros.push(await nuevaSesion({ inviteCode: invitacion.code, prefijo: "pan" }));
  for (const m of miembros) {
    await m.page.goto(`/servers/${servidor.id}`);
    await expect(botonCanal(m.page, canal.name)).toBeVisible();
  }
  return { dueno, servidor, canal, miembros };
}

async function entrar(sesion: Sesion, canal: string): Promise<void> {
  await botonCanal(sesion.page, canal).click();
  await expect(estado(sesion.page)).toHaveText("Conectado", { timeout: 25_000 });
}

interface Instrumentada {
  __capturas: MediaStreamTrack[];
  __pcs: RTCPeerConnection[];
}

/** Registra las pistas de captura y las conexiones WebRTC de la página (antes de cargar la app y recargar). */
async function instrumentar(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const w = window as unknown as Instrumentada;
    w.__capturas = [];
    w.__pcs = [];
    const original = navigator.mediaDevices.getDisplayMedia.bind(navigator.mediaDevices);
    navigator.mediaDevices.getDisplayMedia = async (restricciones) => {
      const flujo = await original(restricciones);
      w.__capturas.push(...flujo.getTracks());
      return flujo;
    };
    window.RTCPeerConnection = new Proxy(window.RTCPeerConnection, {
      construct(objetivo, args, nuevo) {
        const pc = Reflect.construct(objetivo, args, nuevo) as RTCPeerConnection;
        w.__pcs.push(pc);
        return pc;
      },
    });
  });
  await page.reload();
}

/** Un cuadrado que se mueve: sin cambios en la pestaña, la captura apenas produce fotogramas. */
async function animar(page: Page): Promise<void> {
  await page.evaluate(() => {
    const estilo = document.createElement("style");
    estilo.textContent = "@keyframes nx-mueve { from { transform: translateX(0); } to { transform: translateX(200px); } }";
    document.head.append(estilo);
    const cuadro = document.createElement("div");
    cuadro.style.cssText = "position:fixed;top:0;left:0;width:48px;height:48px;background:#f0f;z-index:99999;pointer-events:none;animation:nx-mueve 1s linear infinite alternate";
    document.body.append(cuadro);
  });
}

const capturas = (page: Page) =>
  page.evaluate(() => (window as unknown as Instrumentada).__capturas.map((t) => ({ kind: t.kind, readyState: t.readyState })));

/** Bytes de vídeo recibidos por WebRTC y cuántos receptores de vídeo existen. Sin suscripción no hay ninguno. */
const videoRecibido = (page: Page) =>
  page.evaluate(async () => {
    let bytes = 0;
    let receptores = 0;
    for (const pc of (window as unknown as Instrumentada).__pcs) {
      try {
        for (const r of (await pc.getStats()).values()) {
          if (r.type === "inbound-rtp" && r.kind === "video") {
            receptores++;
            bytes += (r.bytesReceived as number | undefined) ?? 0;
          }
        }
      } catch {
        // Conexión cerrada: no cuenta.
      }
    }
    return { bytes, receptores };
  });

/** El vídeo tiene dimensiones y avanza: espera dos fotogramas presentados y comprueba que `currentTime` crece. */
const reproduciendo = (page: Page) =>
  page.evaluate(async () => {
    const v = document.querySelector<HTMLVideoElement>('[data-testid="stream-video"]');
    if (!v || !v.requestVideoFrameCallback) return { ancho: 0, alto: 0, avanza: false };
    const fotograma = () => new Promise<boolean>((resolve) => {
      const limite = setTimeout(() => resolve(false), 3000);
      v.requestVideoFrameCallback(() => {
        clearTimeout(limite);
        resolve(true);
      });
    });
    const antes = v.currentTime;
    const dos = (await fotograma()) && (await fotograma());
    return { ancho: v.videoWidth, alto: v.videoHeight, avanza: dos && v.currentTime > antes };
  });

async function compartir(sesion: Sesion): Promise<void> {
  const boton = botonCompartir(sesion.page);
  await expect(boton).toHaveText("Compartir pantalla");
  await expect(boton).toHaveAttribute("aria-pressed", "false");
  await boton.click();
  await expect(boton).toHaveText("Dejar de compartir", { timeout: 20_000 });
  await expect(boton).toHaveAttribute("aria-pressed", "true");
}

test("A comparte y B lo ve tras pulsar «Ver»: el vídeo avanza, solo se suscribe al mirar y se suelta al dejar de mirar", async ({ nuevaSesion, request }, testInfo) => {
  const { canal, miembros: [a, b, c] } = await escenario(nuevaSesion, request, 3);
  await instrumentar(a!.page);
  await instrumentar(b!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await entrar(b!, canal.name);
  await expect(audiosRemotos(b!.page)).toHaveCount(1, { timeout: 20_000 }); // el micrófono de A

  await compartir(a!);

  // Para quien está fuera de la llamada, el listado marca quién transmite (viene del estado de la API).
  await expect(fila(c!.page, canal.name, a!).getByTestId("live-badge")).toBeVisible({ timeout: 20_000 });
  await expect(fila(c!.page, canal.name, b!).getByTestId("live-badge")).toHaveCount(0);
  // En la llamada, la marca y el botón «Ver» están en el listado y el panel ofrece la vista de transmisiones.
  await expect(verEnLista(b!.page, a!)).toBeVisible();
  await expect(panel(b!.page).getByRole("button", { name: "Ver transmisiones (1)" })).toBeVisible();

  // Aún nadie la mira: no hay vídeo suscrito ni audio de pantalla.
  expect(await videoRecibido(b!.page)).toEqual({ bytes: 0, receptores: 0 });
  await expect(audiosRemotos(b!.page)).toHaveCount(1);

  await verEnLista(b!.page, a!).click();
  await expect(escenarioVista(b!.page)).toBeVisible();
  await expect(video(b!.page)).toBeVisible();
  await expect.poll(() => reproduciendo(b!.page), { timeout: 30_000, intervals: [250, 500, 1000] }).toMatchObject({ avanza: true });
  const dim = await reproduciendo(b!.page);
  expect(dim.ancho).toBeGreaterThan(0);
  expect(dim.alto).toBeGreaterThan(0);
  expect((await videoRecibido(b!.page)).bytes).toBeGreaterThan(0);
  // El audio de la pantalla se reproduce al verla (micrófono + audio de pantalla).
  await expect(audiosRemotos(b!.page)).toHaveCount(2, { timeout: 20_000 });

  mkdirSync(CAPTURAS_DIR, { recursive: true });
  const ruta = join(CAPTURAS_DIR, "09-pantalla.png");
  await b!.page.screenshot({ path: ruta, fullPage: true });
  await testInfo.attach("09-pantalla", { path: ruta, contentType: "image/png" });

  // Dejar de ver: se desuscribe (el vídeo deja de recibirse y el audio de pantalla se va), la marca sigue.
  await escenarioVista(b!.page).getByRole("button", { name: "Dejar de ver" }).first().click();
  await expect(video(b!.page)).toHaveCount(0);
  await expect(audiosRemotos(b!.page)).toHaveCount(1, { timeout: 20_000 });
  await expect.poll(async () => {
    const antes = (await videoRecibido(b!.page)).bytes;
    await b!.page.evaluate(() => new Promise<void>((resolve) => setTimeout(resolve, 1000)));
    return (await videoRecibido(b!.page)).bytes - antes;
  }, { timeout: 30_000 }).toBe(0);
  await expect(fila(b!.page, canal.name, a!).getByTestId("live-badge")).toBeVisible();

  // La propia captura sigue viva y con la pista de audio de pantalla.
  expect((await capturas(a!.page)).map((t) => t.readyState)).toContain("live");
});

test("dejar de compartir quita la transmisión de quien la mira y la marca del listado", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b, c] } = await escenario(nuevaSesion, request, 3);
  await instrumentar(a!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await entrar(b!, canal.name);
  await compartir(a!);
  await verEnLista(b!.page, a!).click();
  await expect(video(b!.page)).toBeVisible();
  await expect(fila(c!.page, canal.name, a!).getByTestId("live-badge")).toBeVisible({ timeout: 20_000 });

  await botonCompartir(a!.page).click();
  await expect(botonCompartir(a!.page)).toHaveText("Compartir pantalla");
  await expect(botonCompartir(a!.page)).toHaveAttribute("aria-pressed", "false");

  await expect(video(b!.page)).toHaveCount(0, { timeout: 20_000 });
  await expect(escenarioVista(b!.page)).toContainText("Nadie está compartiendo pantalla");
  await expect(fila(b!.page, canal.name, a!).getByTestId("live-badge")).toHaveCount(0, { timeout: 20_000 });
  await expect(fila(c!.page, canal.name, a!).getByTestId("live-badge")).toHaveCount(0, { timeout: 20_000 });
  await expect(panel(b!.page).getByRole("button", { name: /^Ver transmisiones/ })).toHaveCount(0);
  // La captura se detuvo: el indicador del navegador se apaga.
  await expect.poll(async () => (await capturas(a!.page)).every((t) => t.readyState === "ended")).toBe(true);
});

test("si se deja de compartir desde la barra del navegador, la interfaz se actualiza", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  await instrumentar(a!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await entrar(b!, canal.name);
  await compartir(a!);
  await expect(fila(b!.page, canal.name, a!).getByTestId("live-badge")).toBeVisible({ timeout: 20_000 });

  // El botón «Dejar de compartir» del navegador termina la pista y emite `ended` (stop() desde la página no lo emite).
  await a!.page.evaluate(() => {
    for (const t of (window as unknown as Instrumentada).__capturas) {
      t.stop();
      t.dispatchEvent(new Event("ended"));
    }
  });

  await expect(botonCompartir(a!.page)).toHaveText("Compartir pantalla", { timeout: 20_000 });
  await expect(botonCompartir(a!.page)).toHaveAttribute("aria-pressed", "false");
  await expect(fila(b!.page, canal.name, a!).getByTestId("live-badge")).toHaveCount(0, { timeout: 20_000 });
  await expect(panel(a!.page).getByRole("alert")).toHaveCount(0);
});

test("cancelar el diálogo del navegador no muestra ningún error", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a] } = await escenario(nuevaSesion, request, 1);
  await a!.page.addInitScript(() => {
    navigator.mediaDevices.getDisplayMedia = () => Promise.reject(new DOMException("Permission denied", "NotAllowedError"));
  });
  await a!.page.reload();
  await entrar(a!, canal.name);

  await botonCompartir(a!.page).click();
  await expect(botonCompartir(a!.page)).toBeEnabled();
  await expect(botonCompartir(a!.page)).toHaveAttribute("aria-pressed", "false");
  await expect(panel(a!.page).getByRole("alert")).toHaveCount(0);
  await expect(a!.page.getByTestId("screen-notice")).toHaveCount(0);
});

test("sin getDisplayMedia (móvil) no hay botón y se explica", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a] } = await escenario(nuevaSesion, request, 1);
  await a!.page.addInitScript(() => {
    Object.defineProperty(navigator.mediaDevices, "getDisplayMedia", { value: undefined, configurable: true });
  });
  await a!.page.reload();
  await entrar(a!, canal.name);

  await expect(botonCompartir(a!.page)).toHaveCount(0);
  await expect(panel(a!.page)).toContainText("Compartir pantalla no está disponible");
});

test("desconectar detiene la captura y quita la transmisión a los demás", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  await instrumentar(a!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await entrar(b!, canal.name);
  await compartir(a!);
  await expect.poll(async () => (await capturas(a!.page)).some((t) => t.readyState === "live")).toBe(true);
  await expect(fila(b!.page, canal.name, a!).getByTestId("live-badge")).toBeVisible({ timeout: 20_000 });

  await panel(a!.page).getByRole("button", { name: "Desconectar" }).click();
  await expect(panel(a!.page)).toHaveCount(0);
  await expect.poll(async () => (await capturas(a!.page)).length > 0 && (await capturas(a!.page)).every((t) => t.readyState === "ended")).toBe(true);
  await expect(fila(b!.page, canal.name, a!)).toHaveCount(0, { timeout: 20_000 });
});

test("al expulsar a quien comparte, su captura se detiene y desaparece del listado", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  await instrumentar(a!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await entrar(b!, canal.name);
  await compartir(a!);
  await verEnLista(b!.page, a!).click();
  await expect(video(b!.page)).toBeVisible();

  await expulsarMiembro(request, dueno, servidor.id, a!.id);

  await expect(estado(a!.page)).toHaveText("Desconectado", { timeout: 20_000 });
  await expect.poll(async () => (await capturas(a!.page)).length > 0 && (await capturas(a!.page)).every((t) => t.readyState === "ended")).toBe(true);
  await expect(fila(b!.page, canal.name, a!)).toHaveCount(0, { timeout: 20_000 });
  await expect(video(b!.page)).toHaveCount(0, { timeout: 20_000 });
});

test("entrar desde «Ver» del listado, pantalla completa y volver al chat", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  await instrumentar(a!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await compartir(a!);

  // B aún no está en la llamada: «Ver» entra al canal y abre la transmisión.
  await expect(verEnLista(b!.page, a!)).toBeVisible({ timeout: 20_000 });
  await verEnLista(b!.page, a!).click();
  await expect(estado(b!.page)).toHaveText("Conectado", { timeout: 25_000 });
  await expect(video(b!.page)).toBeVisible({ timeout: 20_000 });
  await expect.poll(() => reproduciendo(b!.page), { timeout: 30_000, intervals: [250, 500, 1000] }).toMatchObject({ avanza: true });

  // Pantalla completa (Fullscreen API) con botón accesible.
  const completa = escenarioVista(b!.page).getByRole("button", { name: "Pantalla completa" });
  await expect(completa).toHaveAttribute("aria-pressed", "false");
  await completa.click();
  await expect(completa).toHaveAttribute("aria-pressed", "true");
  await expect.poll(() => b!.page.evaluate(() => document.fullscreenElement?.className ?? "")).toContain("stage-viewer");
  await completa.click();
  await expect(completa).toHaveAttribute("aria-pressed", "false");
  await expect.poll(() => b!.page.evaluate(() => document.fullscreenElement === null)).toBe(true);

  // Volver al chat: el chat del canal de texto sigue accesible y la transmisión también.
  const vista = b!.page.getByRole("group", { name: "Vista principal" });
  await vista.getByRole("button", { name: "Chat" }).click();
  await expect(b!.page.getByLabel(/^Mensaje en /)).toBeVisible();
  await expect(escenarioVista(b!.page)).toHaveCount(0);
  await expect(panel(b!.page).getByRole("button", { name: /^Ver transmisiones/ })).toBeVisible();
  await vista.getByRole("button", { name: /^Transmisiones/ }).click();
  await expect(escenarioVista(b!.page)).toBeVisible();
});

test("ensordecer silencia también el audio de la pantalla", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  await instrumentar(a!.page);
  await animar(a!.page);
  await entrar(a!, canal.name);
  await entrar(b!, canal.name);
  await compartir(a!);
  await verEnLista(b!.page, a!).click();
  await expect(audiosRemotos(b!.page)).toHaveCount(2, { timeout: 20_000 });
  const todosSilenciados = () => audiosRemotos(b!.page).evaluateAll((els) => els.every((e) => (e as HTMLAudioElement).muted));
  await expect.poll(todosSilenciados).toBe(false);

  await panel(b!.page).getByRole("button", { name: "Ensordecer" }).click();
  await expect.poll(todosSilenciados).toBe(true);
});

type Caja = { x: number; y: number; width: number; height: number };
/** Intersección de rectángulos (los que solo se tocan por el borde no solapan). */
const solapan = (a: Caja, b: Caja) => a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
/** `a` está entero dentro de `b` (con un píxel de margen). */
const contenida = (a: Caja, b: Caja, margen = 1) =>
  a.x >= b.x - margen && a.y >= b.y - margen && a.x + a.width <= b.x + b.width + margen && a.y + a.height <= b.y + b.height + margen;

for (const [ancho, alto] of [[360, 740], [800, 600], [1280, 720]] as const) {
  test(`diseño a ${ancho}px: la vista de transmisiones, la tarjeta de voz de la barra lateral y los canales no se solapan`, async ({ nuevaSesion, request }, testInfo) => {
    const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
    await instrumentar(a!.page);
    await animar(a!.page);
    await entrar(a!, canal.name);
    await compartir(a!);

    const page = b!.page;
    await page.setViewportSize({ width: ancho, height: alto });
    await entrar(b!, canal.name);
    await expect(verEnLista(page, a!)).toBeVisible({ timeout: 20_000 });
    await verEnLista(page, a!).click();
    await expect(video(page)).toBeVisible();
    await expect.poll(() => reproduciendo(page), { timeout: 30_000, intervals: [250, 500, 1000] }).toMatchObject({ avanza: true });

    const caja = async (l: ReturnType<Page["locator"]>) => (await l.boundingBox())!;
    const margen = 1;
    const vista = escenarioVista(page);
    await expect.poll(async () => (await caja(panel(page))).height).toBeGreaterThan(0);
    const p = await caja(panel(page));
    const v = await caja(vista);
    const lateral = await caja(barra(page));
    const cabecera = await caja(page.getByRole("group", { name: "Vista principal" }));

    // La tarjeta de voz está entera en pantalla, dentro de la barra lateral, y ni la vista ni el selector de vista la tapan.
    expect(p.y + p.height).toBeLessThanOrEqual(alto + margen);
    expect(contenida(p, lateral)).toBe(true);
    expect(solapan(p, v)).toBe(false);
    expect(solapan(p, cabecera)).toBe(false);
    // Nada se sale por los lados.
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    expect(v.x + v.width).toBeLessThanOrEqual(ancho + margen);
    expect(cabecera.x + cabecera.width).toBeLessThanOrEqual(ancho + margen);
    // El vídeo cabe en su vista y tiene tamaño.
    const vid = await caja(video(page));
    expect(vid.width).toBeGreaterThan(0);
    expect(vid.height).toBeGreaterThan(0);
    expect(vid.x + vid.width).toBeLessThanOrEqual(v.x + v.width + margen);
    // Los controles de la llamada siguen a la vista.
    await expect(botonCompartir(page)).toBeInViewport();
    const ctrl = await caja(botonCompartir(page));
    expect(ctrl.y + ctrl.height).toBeLessThanOrEqual(alto + margen);
    // La lista de canales sigue siendo alcanzable: se desplaza la barra hasta el botón de voz, que queda visible,
    // dentro de la barra lateral y sin que la tarjeta lo tape.
    await botonCanal(page, canal.name).scrollIntoViewIfNeeded();
    const boton = await caja(botonCanal(page, canal.name));
    const p2 = await caja(panel(page));
    expect(boton.height).toBeGreaterThan(0);
    expect(contenida(boton, lateral)).toBe(true);
    expect(solapan(boton, p2)).toBe(false);

    mkdirSync(CAPTURAS_DIR, { recursive: true });
    const ruta = join(CAPTURAS_DIR, `10-pantalla-${ancho}.png`);
    await page.screenshot({ path: ruta });
    await testInfo.attach(`10-pantalla-${ancho}`, { path: ruta, contentType: "image/png" });
  });
}
