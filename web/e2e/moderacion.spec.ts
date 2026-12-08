import { abrirMiembros, cambiarSilencioDeServidor, cambiarVeto, crearCanalDeVoz, crearInvitacion, crearServidor, crearUsuario, cambiarRol, expect, sufijo, test, type Sesion, type ServidorCreado } from "./support";
import type { Page } from "@playwright/test";

// Moderación básica de la Fase 5 contra la API y LiveKit reales (voz con el micrófono falso de Chromium, ver playwright.config.ts).
// Quien modera es el propietario del servidor desechable de cada prueba. Las esperas son siempre sobre el estado visible.
test.describe.configure({ timeout: 120_000 });

type NuevaSesion = (opciones?: { inviteCode?: string; prefijo?: string }) => Promise<Sesion>;

const panel = (page: Page) => page.getByRole("region", { name: "Conexión de voz" });
const estado = (page: Page) => panel(page).locator(".voice-status");
const barra = (page: Page) => page.getByRole("complementary", { name: "Canales" });
const botonCanal = (page: Page, nombre: string) => barra(page).getByRole("button", { name: `Canal de voz ${nombre}` });
const participantes = (page: Page, canal: string) =>
  barra(page).getByRole("list", { name: `Participantes en ${canal}` }).getByTestId("voice-participant");
const fila = (page: Page, canal: string, sesion: Sesion) => participantes(page, canal).filter({ hasText: sesion.cuenta.displayName });
const botonMicro = (page: Page) => panel(page).getByRole("button", { name: /^(Silenciar|Activar micrófono)$/ });
const botonCompartir = (page: Page) => panel(page).getByRole("button", { name: /^(Compartir pantalla|Dejar de compartir)$/ });
const video = (page: Page) => page.getByTestId("stream-video");

interface Escenario {
  dueno: Sesion;
  servidor: ServidorCreado;
  codigo: string;
  canal: { id: string; name: string };
  miembros: Sesion[];
}

/** El propietario (con la página del servidor abierta) y `n` miembros con una sala de voz. */
async function escenario(nuevaSesion: NuevaSesion, request: Parameters<typeof crearUsuario>[0], n: number): Promise<Escenario> {
  const dueno = await nuevaSesion({ prefijo: "dueno" });
  const servidor = await crearServidor(request, dueno, `Moderar ${sufijo()}`);
  const invitacion = await crearInvitacion(request, dueno, servidor.id);
  const canal = await crearCanalDeVoz(request, dueno, servidor.id, `sala-${sufijo()}`);
  const miembros: Sesion[] = [];
  for (let i = 0; i < n; i++) miembros.push(await nuevaSesion({ inviteCode: invitacion.code, prefijo: "mod" }));
  for (const s of [dueno, ...miembros]) {
    await s.page.goto(`/servers/${servidor.id}`);
    await expect(botonCanal(s.page, canal.name)).toBeVisible();
  }
  return { dueno, servidor, codigo: invitacion.code, canal, miembros };
}

async function entrar(sesion: Sesion, canal: string): Promise<void> {
  await botonCanal(sesion.page, canal).click();
  await expect(estado(sesion.page)).toHaveText("Conectado", { timeout: 25_000 });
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

test("silenciar en el servidor: el miembro ve el micro deshabilitado y el indicador, los demás el indicador; quitarlo lo restaura", async ({ nuevaSesion, request }) => {
  const { dueno, canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal.name;
  await entrar(a!, nombre);
  await entrar(b!, nombre);
  await expect(fila(dueno.page, nombre, a!)).toBeVisible();
  await expect(botonMicro(a!.page)).toBeEnabled();

  await dueno.page.getByRole("button", { name: `Silenciar a ${a!.cuenta.displayName} en el servidor` }).click();

  // El afectado: micrófono deshabilitado con explicación; el resto y el moderador: indicador junto a su nombre.
  await expect(botonMicro(a!.page)).toBeDisabled({ timeout: 20_000 });
  await expect(botonMicro(a!.page)).toHaveAttribute("aria-pressed", "true");
  await expect(panel(a!.page).getByTestId("server-muted-notice")).toContainText("Un moderador te ha silenciado");
  for (const sesion of [a!, b!, dueno]) await expect(fila(sesion.page, nombre, a!).getByTestId("server-muted")).toBeVisible({ timeout: 20_000 });
  await expect(fila(b!.page, nombre, b!).getByTestId("server-muted")).toHaveCount(0);
  // Un miembro no ve acciones de moderación.
  await expect(b!.page.getByRole("button", { name: /en el servidor$/ })).toHaveCount(0);
  await expect(dueno.page.getByRole("button", { name: `Quitar silencio de servidor a ${a!.cuenta.displayName}` })).toBeVisible();

  await dueno.page.getByRole("button", { name: `Quitar silencio de servidor a ${a!.cuenta.displayName}` }).click();
  for (const sesion of [a!, b!, dueno]) await expect(fila(sesion.page, nombre, a!).getByTestId("server-muted")).toHaveCount(0, { timeout: 20_000 });
  // Sin reconectar, el micrófono vuelve a poder activarse.
  await expect(botonMicro(a!.page)).toBeEnabled({ timeout: 20_000 });
  await expect(panel(a!.page).getByTestId("server-muted-notice")).toHaveCount(0);
  await botonMicro(a!.page).click();
  await expect(botonMicro(a!.page)).toHaveAttribute("aria-pressed", "false");
  await expect(estado(a!.page)).toHaveText("Conectado");
});

test("cortar la pantalla: el espectador deja de ver la transmisión y quien compartía ve el aviso y no puede volver a compartir", async ({ nuevaSesion, request }) => {
  const { dueno, canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const nombre = canal.name;
  await animar(a!.page);
  await entrar(a!, nombre);
  await entrar(b!, nombre);

  await botonCompartir(a!.page).click();
  await expect(botonCompartir(a!.page)).toHaveText("Dejar de compartir", { timeout: 20_000 });
  await barra(b!.page).getByRole("button", { name: `Ver la transmisión de ${a!.cuenta.displayName}` }).click();
  await expect(video(b!.page)).toBeVisible();
  await expect(fila(dueno.page, nombre, a!).getByTestId("live-badge")).toBeVisible({ timeout: 20_000 });

  await dueno.page.getByRole("button", { name: `Cortar la pantalla de ${a!.cuenta.displayName}` }).click();

  await expect(video(b!.page)).toHaveCount(0, { timeout: 20_000 });
  await expect(fila(b!.page, nombre, a!).getByTestId("live-badge")).toHaveCount(0, { timeout: 20_000 });
  await expect(fila(dueno.page, nombre, a!).getByTestId("live-badge")).toHaveCount(0, { timeout: 20_000 });
  await expect(panel(a!.page).getByTestId("screen-notice")).toHaveText("Un moderador ha detenido tu pantalla compartida.", { timeout: 20_000 });
  await expect(botonCompartir(a!.page)).toHaveText("Compartir pantalla");
  await expect(botonCompartir(a!.page)).toBeDisabled();
  await expect(estado(a!.page)).toHaveText("Conectado");
  // Sigue en la sala y con el micrófono: solo se le quitó la pantalla.
  await expect(fila(b!.page, nombre, a!)).toBeVisible();
});

test("desconectar de la voz: el miembro ve el motivo y puede volver a entrar", async ({ nuevaSesion, request }) => {
  const { dueno, canal, miembros: [a] } = await escenario(nuevaSesion, request, 1);
  const nombre = canal.name;
  await entrar(a!, nombre);
  await dueno.page.getByRole("button", { name: `Desconectar a ${a!.cuenta.displayName} de la voz` }).click();

  await expect(estado(a!.page)).toHaveText("Desconectado", { timeout: 20_000 });
  await expect(panel(a!.page).getByRole("alert")).toContainText("moderador te ha desconectado");
  await expect(participantes(dueno.page, nombre)).toHaveCount(0, { timeout: 20_000 });
  await panel(a!.page).getByRole("button", { name: "Volver a entrar" }).click();
  await expect(estado(a!.page)).toHaveText("Conectado", { timeout: 25_000 });
});

test("vetar: el afectado ve el aviso, no puede volver con una invitación y levantar el veto lo permite; el registro lo anota", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, codigo, miembros: [a] } = await escenario(nuevaSesion, request, 1);

  await abrirMiembros(dueno.page);
  await dueno.page.getByRole("button", { name: `Vetar a ${a!.cuenta.displayName}`, exact: true }).click();
  await expect(dueno.page.getByRole("dialog")).toContainText("no podrá volver");
  await dueno.page.getByRole("dialog").getByRole("button", { name: "Vetar", exact: true }).click();

  await expect(a!.page.getByRole("status").filter({ hasText: "Te han vetado de este servidor" })).toBeVisible({ timeout: 20_000 });
  await expect(a!.page.getByRole("status").filter({ hasText: "Te han expulsado" })).toHaveCount(0);

  // Con la invitación vigente sigue sin poder entrar.
  await a!.page.goto(`/invite/${codigo}`);
  await expect(a!.page.getByRole("alert")).toContainText("Te han vetado de este servidor");

  await dueno.page.goto(`/servers/${servidor.id}/settings`);
  const vetados = dueno.page.getByRole("region", { name: "Vetados" });
  await expect(vetados.getByTestId("ban-item").filter({ hasText: a!.cuenta.displayName })).toBeVisible();
  await expect(dueno.page.getByRole("region", { name: "Registro de moderación" }).getByTestId("moderation-entry").filter({ hasText: `vetó a ${a!.cuenta.displayName}` })).toBeVisible();

  await vetados.getByRole("button", { name: `Levantar el veto a ${a!.cuenta.displayName}` }).click();
  await expect(vetados.getByTestId("ban-item")).toHaveCount(0);
  await expect(dueno.page.getByTestId("moderation-entry").filter({ hasText: `levantó el veto a ${a!.cuenta.displayName}` })).toBeVisible({ timeout: 20_000 });

  await a!.page.goto(`/invite/${codigo}`);
  await expect(a!.page).toHaveURL(new RegExp(`/servers/${servidor.id}$`));
  await expect(a!.page.getByRole("heading", { name: servidor.name, level: 1 })).toBeVisible();
});

test("la jerarquía oculta las acciones: un Admin solo modera a un Member y nadie al propietario ni a sí mismo", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, miembros: [admin, otroAdmin, miembro] } = await escenario(nuevaSesion, request, 3);
  await cambiarRol(request, dueno, servidor.id, admin!.id, "Admin");
  await cambiarRol(request, dueno, servidor.id, otroAdmin!.id, "Admin");
  await admin!.page.reload();
  await abrirMiembros(admin!.page);
  const lista = admin!.page.getByRole("complementary", { name: "Miembros" });
  await expect(lista.getByRole("button", { name: `Vetar a ${miembro!.cuenta.displayName}`, exact: true })).toBeVisible();
  await expect(lista.getByRole("button", { name: `Expulsar a ${miembro!.cuenta.displayName}`, exact: true })).toBeVisible();
  await expect(lista.getByRole("button", { name: `Vetar a ${otroAdmin!.cuenta.displayName}`, exact: true })).toHaveCount(0);
  await expect(lista.getByRole("button", { name: `Vetar a ${admin!.cuenta.displayName}`, exact: true })).toHaveCount(0);
  await expect(lista.getByRole("button", { name: `Vetar a ${dueno.cuenta.displayName}`, exact: true })).toHaveCount(0);
  // Un Member no ve ninguna.
  await miembro!.page.reload();
  await abrirMiembros(miembro!.page);
  await expect(miembro!.page.getByRole("complementary", { name: "Miembros" }).getByRole("button", { name: /^(Vetar|Expulsar) a / })).toHaveCount(0);
});

test("el registro de moderación muestra las acciones, la más nueva primero, y «Cargar más» pagina por cursor", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);

  await cambiarSilencioDeServidor(request, dueno, servidor.id, b!.id, true);
  // 52 entradas más (26 vetos y 26 levantamientos) para superar la página de 50.
  for (let i = 0; i < 26; i++) {
    expect(await cambiarVeto(request, dueno, servidor.id, a!.id, true)).toBe(204);
    expect(await cambiarVeto(request, dueno, servidor.id, a!.id, false)).toBe(204);
  }

  await dueno.page.goto(`/servers/${servidor.id}/settings`);
  const registro = dueno.page.getByRole("region", { name: "Registro de moderación" });
  const entradas = registro.getByTestId("moderation-entry");
  await expect(entradas).toHaveCount(50);
  await expect(entradas.first()).toContainText(`levantó el veto a ${a!.cuenta.displayName}`);
  await expect(entradas.first()).toContainText(dueno.cuenta.displayName);

  await registro.getByRole("button", { name: "Cargar más" }).click();
  await expect(entradas).toHaveCount(53);
  await expect(entradas.last()).toContainText(`silenció en el servidor a ${b!.cuenta.displayName}`);
  await expect(registro.getByRole("button", { name: "Cargar más" })).toHaveCount(0);
});
