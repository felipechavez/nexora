import { mkdirSync } from "node:fs";
import { join } from "node:path";
import {
  borrarCanal, CAPTURAS_DIR, crearCanalDeVoz, crearInvitacion, crearServidor, crearUsuario, expect, expulsarMiembro, sufijo, test,
  type Sesion, type Usuario, type ServidorCreado,
} from "./support";
import type { Page } from "@playwright/test";

// Voz de la Fase 3 contra la API y LiveKit reales, con el micrófono falso de Chromium (ver playwright.config.ts).
// Las esperas son siempre sobre el estado visible (expect / poll), nunca tiempos fijos.
test.describe.configure({ timeout: 90_000 });

type NuevaSesion = (opciones?: { inviteCode?: string; prefijo?: string }) => Promise<Sesion>;

const panel = (page: Page) => page.getByRole("region", { name: "Conexión de voz" });
const estado = (page: Page) => panel(page).locator(".voice-status");
const barra = (page: Page) => page.getByRole("complementary", { name: "Canales" });
const participantes = (page: Page, canal: string) =>
  barra(page).getByRole("list", { name: `Participantes en ${canal}` }).getByTestId("voice-participant");
const fila = (page: Page, canal: string, sesion: Sesion) => participantes(page, canal).filter({ hasText: sesion.cuenta.displayName });
const audiosRemotos = (page: Page) => page.locator("[data-voice-audio] audio");

/** Registra las pistas de micrófono que abre la página (hay que llamarlo antes de cargar la app y recargar). */
async function registrarPistas(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const w = window as unknown as { __pistas: MediaStreamTrack[] };
    w.__pistas = [];
    const original = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
    navigator.mediaDevices.getUserMedia = async (restricciones) => {
      const flujo = await original(restricciones);
      w.__pistas.push(...flujo.getAudioTracks());
      return flujo;
    };
  });
  await page.reload();
}

const pistas = (page: Page) =>
  page.evaluate(() => (window as unknown as { __pistas: MediaStreamTrack[] }).__pistas.map((t) => ({ enabled: t.enabled, readyState: t.readyState })));

interface Escenario {
  dueno: Usuario;
  servidor: ServidorCreado;
  canales: { id: string; name: string }[];
  miembros: Sesion[];
}

/** Servidor desechable con canales de voz y `n` miembros con la página del servidor abierta. */
async function escenario(nuevaSesion: NuevaSesion, request: Parameters<typeof crearUsuario>[0], n: number, numCanales = 1): Promise<Escenario> {
  const dueno = await crearUsuario(request, undefined, "dueno");
  const servidor = await crearServidor(request, dueno, `Voz ${sufijo()}`);
  const invitacion = await crearInvitacion(request, dueno, servidor.id);
  const canales: Escenario["canales"] = [];
  for (let i = 0; i < numCanales; i++) canales.push(await crearCanalDeVoz(request, dueno, servidor.id, `sala${i}-${sufijo()}`));
  const miembros: Sesion[] = [];
  for (let i = 0; i < n; i++) miembros.push(await nuevaSesion({ inviteCode: invitacion.code, prefijo: "voz" }));
  for (const m of miembros) {
    await m.page.goto(`/servers/${servidor.id}`);
    for (const c of canales) await expect(botonCanal(m.page, c.name)).toBeVisible();
  }
  return { dueno, servidor, canales, miembros };
}

const botonCanal = (page: Page, nombre: string) => barra(page).getByRole("button", { name: `Canal de voz ${nombre}` });

async function entrar(sesion: Sesion, canal: string): Promise<void> {
  await botonCanal(sesion.page, canal).click();
  await expect(estado(sesion.page)).toHaveText("Conectado", { timeout: 25_000 });
}

test("dos miembros entran al mismo canal y se ven; un tercero fuera de la llamada ve a los dos", async ({ nuevaSesion, request }, testInfo) => {
  const { canales: [canal], miembros: [a, b, c] } = await escenario(nuevaSesion, request, 3);
  const nombre = canal!.name;

  await entrar(a!, nombre);
  await entrar(b!, nombre);

  for (const [yo, otro] of [[a!, b!], [b!, a!]] as const) {
    await expect(participantes(yo.page, nombre)).toHaveCount(2);
    await expect(fila(yo.page, nombre, otro)).toBeVisible();
    await expect(estado(yo.page)).toHaveText("Conectado");
    await expect(panel(yo.page)).toContainText(nombre);
  }
  // El audio remoto llega y se adjunta a un <audio> (TrackSubscribed).
  await expect(audiosRemotos(a!.page)).toHaveCount(1, { timeout: 20_000 });
  await expect(audiosRemotos(b!.page)).toHaveCount(1);

  // Quien no está en la llamada también ve quién hay dentro.
  await expect(participantes(c!.page, nombre)).toHaveCount(2);
  await expect(fila(c!.page, nombre, a!)).toBeVisible();
  await expect(fila(c!.page, nombre, b!)).toBeVisible();
  await expect(panel(c!.page)).toHaveCount(0);

  mkdirSync(CAPTURAS_DIR, { recursive: true });
  const ruta = join(CAPTURAS_DIR, "07-voz.png");
  await a!.page.screenshot({ path: ruta, fullPage: true });
  await testInfo.attach("07-voz", { path: ruta, contentType: "image/png" });
});

test("silenciar se refleja en la vista del otro y se puede quitar", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal!.name;
  await entrar(a!, nombre);
  await entrar(b!, nombre);
  await expect(fila(b!.page, nombre, a!)).toBeVisible();

  const silenciar = panel(a!.page).getByRole("button", { name: "Silenciar" });
  await expect(silenciar).toHaveAttribute("aria-pressed", "false");
  await silenciar.click();
  await expect(silenciar).toHaveAttribute("aria-pressed", "true");
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Silenciado" })).toBeVisible();
  // También lo ve el propio usuario en su lista, que viene de la API y no de su estado local.
  await expect(fila(a!.page, nombre, a!).getByRole("img", { name: "Silenciado" })).toBeVisible();

  await silenciar.click();
  await expect(silenciar).toHaveAttribute("aria-pressed", "false");
  await expect(fila(b!.page, nombre, a!).getByRole("img")).toHaveCount(0);
});

test("ensordecer silencia el audio remoto y el micrófono, y al quitarlo se restaura el silencio previo", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal!.name;
  await entrar(a!, nombre);
  await entrar(b!, nombre);
  await expect(audiosRemotos(a!.page)).toHaveCount(1, { timeout: 20_000 });
  const todosSilenciados = () => audiosRemotos(a!.page).evaluateAll((els) => els.every((e) => (e as HTMLAudioElement).muted));

  const silenciar = panel(a!.page).getByRole("button", { name: "Silenciar" });
  const ensordecer = panel(a!.page).getByRole("button", { name: "Ensordecer" });
  await expect.poll(todosSilenciados).toBe(false);

  // Primero se silencia a mano y después se ensordece.
  await silenciar.click();
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Silenciado" })).toBeVisible();
  await ensordecer.click();
  await expect(ensordecer).toHaveAttribute("aria-pressed", "true");
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Ensordecido" })).toBeVisible();
  await expect.poll(todosSilenciados).toBe(true);

  // Al quitar el ensordecido vuelve el audio, pero el silencio previo se conserva.
  await ensordecer.click();
  await expect(ensordecer).toHaveAttribute("aria-pressed", "false");
  await expect.poll(todosSilenciados).toBe(false);
  await expect(silenciar).toHaveAttribute("aria-pressed", "true");
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Silenciado" })).toBeVisible();
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Ensordecido" })).toHaveCount(0);

  // Pulsar «Silenciar» estando ensordecido quita las dos cosas (como Discord).
  await ensordecer.click();
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Ensordecido" })).toBeVisible();
  await silenciar.click();
  await expect(ensordecer).toHaveAttribute("aria-pressed", "false");
  await expect(silenciar).toHaveAttribute("aria-pressed", "false");
  await expect(fila(b!.page, nombre, a!).getByRole("img")).toHaveCount(0);
});

test("desconectar saca al usuario de la lista del otro y del panel", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal!.name;
  await entrar(a!, nombre);
  await entrar(b!, nombre);
  await expect(participantes(b!.page, nombre)).toHaveCount(2);

  await panel(a!.page).getByRole("button", { name: "Desconectar" }).click();
  await expect(panel(a!.page)).toHaveCount(0);
  await expect(participantes(b!.page, nombre)).toHaveCount(1);
  await expect(fila(b!.page, nombre, a!)).toHaveCount(0);
  await expect(audiosRemotos(a!.page)).toHaveCount(0);
});

test("cambiar a otro canal de voz desconecta del anterior", async ({ nuevaSesion, request }) => {
  const { canales: [uno, dos], miembros: [a, b] } = await escenario(nuevaSesion, request, 2, 2);
  await entrar(a!, uno!.name);
  await expect(fila(b!.page, uno!.name, a!)).toBeVisible();

  await entrar(a!, dos!.name);
  await expect(panel(a!.page)).toContainText(dos!.name);
  await expect(fila(b!.page, dos!.name, a!)).toBeVisible();
  await expect(fila(b!.page, uno!.name, a!)).toHaveCount(0);
  await expect(fila(a!.page, uno!.name, a!)).toHaveCount(0);
});

test("al expulsar a un usuario su cliente queda desconectado de la voz", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, canales: [canal], miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal!.name;
  await registrarPistas(a!.page);
  await entrar(a!, nombre);
  await entrar(b!, nombre);
  await expect(fila(b!.page, nombre, a!)).toBeVisible();
  await expect.poll(async () => (await pistas(a!.page)).some((p) => p.readyState === "live")).toBe(true);

  await expulsarMiembro(request, dueno, servidor.id, a!.id);

  await expect(estado(a!.page)).toHaveText("Desconectado");
  await expect(panel(a!.page).getByRole("alert")).toContainText(/sacado|perdido el acceso/);
  await expect(panel(a!.page).getByRole("button", { name: "Volver a entrar" })).toHaveCount(0);
  await expect(audiosRemotos(a!.page)).toHaveCount(0);
  await expect(fila(b!.page, nombre, a!)).toHaveCount(0);
  // El micrófono se apaga de verdad (el piloto del navegador se va): las pistas quedan terminadas.
  await expect.poll(async () => (await pistas(a!.page)).every((p) => p.readyState === "ended")).toBe(true);
});

test("al borrar el canal se corta la llamada y se explica", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, canales: [canal], miembros: [a] } = await escenario(nuevaSesion, request, 1);
  await entrar(a!, canal!.name);

  await borrarCanal(request, dueno, servidor.id, canal!.id);

  await expect(estado(a!.page)).toHaveText("Desconectado");
  await expect(panel(a!.page).getByRole("alert")).toContainText(/borrado|cerrado/);
  await panel(a!.page).getByRole("button", { name: "Cerrar" }).click();
  await expect(panel(a!.page)).toHaveCount(0);
});

test("sin permiso de micrófono se entra solo escuchando y los demás lo ven silenciado", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal!.name;
  // El flag de Chromium concede el micrófono siempre: se simula la denegación del navegador solo en esta página.
  await a!.page.addInitScript(() => {
    navigator.mediaDevices.getUserMedia = () => Promise.reject(new DOMException("denegado", "NotAllowedError"));
  });
  await a!.page.reload();
  await expect(botonCanal(a!.page, nombre)).toBeVisible();

  await entrar(a!, nombre);
  await expect(panel(a!.page)).toContainText("solo escuchando");
  await expect(panel(a!.page).getByRole("button", { name: "Activar micrófono" })).toBeVisible();
  await expect(panel(a!.page).getByRole("button", { name: "Ensordecer" })).toBeEnabled();
  await entrar(b!, nombre);
  await expect(fila(b!.page, nombre, a!).getByRole("img", { name: "Silenciado" })).toBeVisible();
});

test("los elementos de la llamada se pueden usar con el teclado y el estado se anuncia", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a] } = await escenario(nuevaSesion, request, 1);
  const boton = botonCanal(a!.page, canal!.name);
  await boton.focus();
  await a!.page.keyboard.press("Enter");
  await expect(panel(a!.page).getByRole("status").first()).toHaveText("Conectado", { timeout: 25_000 });

  const silenciar = panel(a!.page).getByRole("button", { name: "Silenciar" });
  await silenciar.focus();
  await a!.page.keyboard.press("Space");
  await expect(silenciar).toHaveAttribute("aria-pressed", "true");

  // Elegir un micrófono lo aplica y recuerda solo su deviceId en localStorage.
  await panel(a!.page).getByText("Dispositivos de audio").click();
  const selector = panel(a!.page).getByLabel("Micrófono");
  await expect(selector.locator("option")).not.toHaveCount(0);
  const valores = await selector.locator("option").evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value));
  const elegido = valores[valores.length - 1]!;
  await selector.selectOption(elegido);
  await expect.poll(() => a!.page.evaluate(() => localStorage.getItem("nexora.voice.input"))).toBe(elegido);
});

test("el indicador de quién habla marca al que emite audio (micrófono falso)", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal!.name;
  await entrar(a!, nombre);
  await entrar(b!, nombre);
  // El micrófono falso emite un pitido periódico: basta con que en algún momento se vea marcado en la vista de B.
  await expect.poll(
    async () => (await fila(b!.page, nombre, a!).getAttribute("data-speaking")) === "true",
    { timeout: 30_000, intervals: [100, 100, 250] },
  ).toBe(true);
  // Y la propia fila también (la de A en su vista).
  await expect.poll(
    async () => (await fila(a!.page, nombre, a!).getAttribute("data-speaking")) === "true",
    { timeout: 30_000, intervals: [100, 100, 250] },
  ).toBe(true);
});

test("silenciar deshabilita la pista de micrófono y desconectar la termina", async ({ nuevaSesion, request }) => {
  const { canales: [canal], miembros: [a] } = await escenario(nuevaSesion, request, 1);
  await registrarPistas(a!.page);
  await entrar(a!, canal!.name);
  const vivas = async () => (await pistas(a!.page)).filter((p) => p.readyState === "live");
  await expect.poll(async () => (await vivas()).length).toBeGreaterThan(0);
  await expect.poll(async () => (await vivas()).every((p) => p.enabled)).toBe(true);

  const silenciar = panel(a!.page).getByRole("button", { name: "Silenciar" });
  await silenciar.click();
  await expect(silenciar).toHaveAttribute("aria-pressed", "true");
  await expect.poll(async () => (await vivas()).every((p) => !p.enabled)).toBe(true);

  await silenciar.click();
  await expect.poll(async () => (await vivas()).some((p) => p.enabled)).toBe(true);

  await panel(a!.page).getByRole("button", { name: "Desconectar" }).click();
  await expect(panel(a!.page)).toHaveCount(0);
  await expect.poll(async () => (await pistas(a!.page)).every((p) => p.readyState === "ended")).toBe(true);
});

type Caja = { x: number; y: number; width: number; height: number };
/** Intersección de rectángulos (los que solo se tocan por el borde no solapan). */
const solapan = (a: Caja, b: Caja) => a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
/** `a` está entero dentro de `b` (con un píxel de margen). */
const contenida = (a: Caja, b: Caja, margen = 1) =>
  a.x >= b.x - margen && a.y >= b.y - margen && a.x + a.width <= b.x + b.width + margen && a.y + a.height <= b.y + b.height + margen;

for (const [ancho, alto] of [[360, 740], [800, 600], [1280, 720]] as const) {
  test(`diseño a ${ancho}px: la tarjeta de voz de la barra lateral no tapa el chat ni los canales`, async ({ nuevaSesion, request }, testInfo) => {
    const { canales: [canal], miembros: [a] } = await escenario(nuevaSesion, request, 1);
    const page = a!.page;
    await page.setViewportSize({ width: ancho, height: alto });
    await page.goto(page.url());
    const compositor = page.getByLabel(/^Mensaje en /);
    await expect(compositor).toBeVisible();

    await entrar(a!, canal!.name);
    await panel(page).getByText("Dispositivos de audio").click();
    await expect(panel(page).getByLabel("Micrófono")).toBeVisible();

    const caja = async (l: ReturnType<Page["locator"]>) => (await l.boundingBox())!;
    await expect.poll(async () => (await caja(panel(page))).height).toBeGreaterThan(0);
    const p = await caja(panel(page));
    const c = await caja(compositor);
    const lateral = await caja(barra(page));
    const margen = 1;
    // La tarjeta de voz vive al pie de la barra lateral: está entera en pantalla, dentro de la barra y no tapa el compositor.
    expect(p.y + p.height).toBeLessThanOrEqual(alto + margen);
    expect(contenida(p, lateral)).toBe(true);
    expect(solapan(p, c)).toBe(false);
    expect(c.height).toBeGreaterThan(0);
    // Y el compositor sigue a la vista (no queda fuera por abajo).
    expect(c.y).toBeGreaterThanOrEqual(0);
    // La lista de canales sigue siendo alcanzable: se desplaza el cuerpo de la barra hasta el botón de voz, que queda visible,
    // dentro de la barra lateral y sin que la tarjeta lo tape.
    await botonCanal(page, canal!.name).scrollIntoViewIfNeeded();
    const boton = await caja(botonCanal(page, canal!.name));
    const p2 = await caja(panel(page));
    expect(boton.height).toBeGreaterThan(0);
    expect(contenida(boton, lateral)).toBe(true);
    expect(solapan(boton, p2)).toBe(false);

    mkdirSync(CAPTURAS_DIR, { recursive: true });
    const ruta = join(CAPTURAS_DIR, `08-voz-${ancho}.png`);
    await page.screenshot({ path: ruta });
    await testInfo.attach(`08-voz-${ancho}`, { path: ruta, contentType: "image/png" });
  });
}
