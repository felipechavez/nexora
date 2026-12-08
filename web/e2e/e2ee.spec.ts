import {
  crearCanalDeVoz, crearInvitacion, crearServidor, expect, secretoAleatorio, sufijo, test, type Sesion, type ServidorCreado,
} from "./support";
import type { Page } from "@playwright/test";

// Cifrado de extremo a extremo de la voz y la pantalla (contraseña por canal) contra la API y LiveKit reales.
// Las contraseñas de estas pruebas son ficticias y solo existen en la memoria de la página. Las esperas son sobre el estado visible.
test.describe.configure({ timeout: 120_000 });

type NuevaSesion = (opciones?: { inviteCode?: string; prefijo?: string }) => Promise<Sesion>;

// Generadas en cada ejecución: solo existen en esta prueba y en la memoria de las páginas.
const CLAVE = secretoAleatorio();
const OTRA_CLAVE = secretoAleatorio();

const panel = (page: Page) => page.getByRole("region", { name: "Conexión de voz" });
const estado = (page: Page) => panel(page).locator(".voice-status");
const barra = (page: Page) => page.getByRole("complementary", { name: "Canales" });
const botonCanal = (page: Page, nombre: string) => barra(page).getByRole("button", { name: `Canal de voz ${nombre}` });
const participantes = (page: Page, canal: string) =>
  barra(page).getByRole("list", { name: `Participantes en ${canal}` }).getByTestId("voice-participant");
const fila = (page: Page, canal: string, sesion: Sesion) => participantes(page, canal).filter({ hasText: sesion.cuenta.displayName });
const botonCompartir = (page: Page) => panel(page).getByRole("button", { name: /^(Compartir pantalla|Dejar de compartir)$/ });
const video = (page: Page) => page.getByTestId("stream-video");
const dialogo = (page: Page) => page.getByRole("dialog");
const campoClave = (page: Page) => dialogo(page).getByLabel("Contraseña del canal");

interface Escenario {
  dueno: Sesion;
  servidor: ServidorCreado;
  codigo: string;
  canal: { id: string; name: string };
  miembros: Sesion[];
}

async function escenario(nuevaSesion: NuevaSesion, request: Parameters<typeof crearServidor>[0], n: number, e2ee = true): Promise<Escenario> {
  const dueno = await nuevaSesion({ prefijo: "dueno" });
  const servidor = await crearServidor(request, dueno, `Cifrado ${sufijo()}`);
  const invitacion = await crearInvitacion(request, dueno, servidor.id);
  const canal = await crearCanalDeVoz(request, dueno, servidor.id, `sala-${sufijo()}`, e2ee);
  const miembros: Sesion[] = [];
  for (let i = 0; i < n; i++) miembros.push(await nuevaSesion({ inviteCode: invitacion.code, prefijo: "cif" }));
  for (const s of [dueno, ...miembros]) {
    await s.page.goto(`/servers/${servidor.id}`);
    await expect(botonCanal(s.page, canal.name)).toBeVisible();
  }
  return { dueno, servidor, codigo: invitacion.code, canal, miembros };
}

/** Entra a un canal cifrado escribiendo la contraseña en el diálogo. */
async function entrarCifrado(sesion: Sesion, canal: string, clave: string): Promise<void> {
  await botonCanal(sesion.page, canal).click();
  await campoClave(sesion.page).fill(clave);
  await dialogo(sesion.page).getByRole("button", { name: "Entrar" }).click();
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

/** Registra todo lo que la página envía y escribe en la consola, para comprobar que la contraseña no sale de ella. */
function vigilar(page: Page, secretos: string[]) {
  const fugas: string[] = [];
  const revisar = (donde: string, texto: string | null | undefined) => {
    for (const secreto of secretos) if (texto?.includes(secreto)) fugas.push(donde);
  };
  page.on("request", (r) => {
    revisar(`petición ${r.method()} ${new URL(r.url()).pathname}`, r.url());
    revisar(`cuerpo ${new URL(r.url()).pathname}`, r.postData());
    revisar(`cabeceras ${new URL(r.url()).pathname}`, JSON.stringify(r.headers()));
  });
  page.on("websocket", (ws) => {
    ws.on("framesent", (f) => revisar("websocket", typeof f.payload === "string" ? f.payload : f.payload.toString("latin1")));
  });
  page.on("console", (m) => revisar("consola", m.text()));
  return fugas;
}

const almacenamiento = (page: Page) =>
  page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }) + document.cookie);

test("dos usuarios con la misma contraseña se oyen cifrados, la pantalla se ve y la contraseña no sale de la página", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  const fugasA = vigilar(a!.page, [CLAVE]);
  const fugasB = vigilar(b!.page, [CLAVE]);
  await animar(a!.page);

  // El canal muestra el candado antes de entrar.
  await expect(botonCanal(a!.page, canal.name).getByTestId("e2ee-lock")).toBeVisible();
  await entrarCifrado(a!, canal.name, CLAVE);
  await entrarCifrado(b!, canal.name, CLAVE);

  // Panel con candado y estado de cifrado por participante (propio y ajeno), sin avisos de descifrado.
  await expect(panel(a!.page).getByTestId("e2ee-status")).toBeVisible();
  await expect(panel(a!.page).getByTestId("e2ee-lock")).toBeVisible();
  await expect(fila(a!.page, canal.name, b!).getByTestId("e2ee-lock")).toBeVisible({ timeout: 25_000 });
  await expect(fila(b!.page, canal.name, a!).getByTestId("e2ee-lock")).toBeVisible({ timeout: 25_000 });
  await expect(fila(a!.page, canal.name, a!).getByTestId("e2ee-lock")).toBeVisible();
  // Se oyen: el audio del otro llega suscrito y descifrado.
  await expect(b!.page.locator("[data-voice-audio] audio")).toHaveCount(1, { timeout: 20_000 });
  await expect(a!.page.getByTestId("decrypt-warning")).toHaveCount(0);
  await expect(b!.page.getByTestId("decrypt-warning")).toHaveCount(0);

  // Pantalla compartida cifrada: simulcast y suscripción manual (solo al mirar) siguen funcionando.
  await botonCompartir(a!.page).click();
  await expect(botonCompartir(a!.page)).toHaveText("Dejar de compartir", { timeout: 20_000 });
  await expect(panel(a!.page).getByText("No se publica nada")).toHaveCount(0);
  await expect(fila(b!.page, canal.name, a!).getByTestId("live-badge")).toBeVisible({ timeout: 20_000 });
  await fila(b!.page, canal.name, a!).getByRole("button", { name: /^Ver la transmisión/ }).click();
  await expect(video(b!.page)).toBeVisible();
  await expect.poll(() => reproduciendo(b!.page), { timeout: 30_000, intervals: [250, 500, 1000] }).toMatchObject({ avanza: true });
  await expect(fila(b!.page, canal.name, a!).getByTestId("e2ee-lock")).toBeVisible();
  await expect(b!.page.getByTestId("decrypt-warning")).toHaveCount(0);
  await expect(b!.page.getByTestId("not-encrypted")).toHaveCount(0);

  // La contraseña no está en el almacenamiento ni en ninguna petición, cabecera, mensaje de WebSocket o línea de consola.
  expect(await almacenamiento(a!.page)).not.toContain(CLAVE);
  expect(await almacenamiento(b!.page)).not.toContain(CLAVE);
  expect(fugasA).toEqual([]);
  expect(fugasB).toEqual([]);
});

test("con una contraseña distinta no se descifra y se avisa; reintroducirla bien lo arregla", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);
  await entrarCifrado(a!, canal.name, CLAVE);
  await entrarCifrado(b!, canal.name, OTRA_CLAVE);

  await expect(b!.page.getByTestId("decrypt-warning")).toContainText(`No se puede descifrar a ${a!.cuenta.displayName}: ¿contraseña distinta?`, { timeout: 30_000 });
  await expect(a!.page.getByTestId("decrypt-warning")).toContainText(`No se puede descifrar a ${b!.cuenta.displayName}`, { timeout: 30_000 });
  await expect(fila(b!.page, canal.name, a!).getByTestId("decrypt-failed")).toBeVisible();

  // B reintroduce la contraseña correcta: vuelve a entrar y el aviso desaparece.
  await panel(b!.page).getByRole("button", { name: "Reintroducir contraseña" }).click();
  await campoClave(b!.page).fill(CLAVE);
  await dialogo(b!.page).getByRole("button", { name: "Volver a entrar" }).click();
  await expect(estado(b!.page)).toHaveText("Conectado", { timeout: 25_000 });
  await expect(fila(b!.page, canal.name, a!).getByTestId("e2ee-lock")).toBeVisible({ timeout: 30_000 });
  await expect(b!.page.getByTestId("decrypt-warning")).toHaveCount(0, { timeout: 30_000 });
  await expect(a!.page.getByTestId("decrypt-warning")).toHaveCount(0, { timeout: 30_000 });
});

test("una contraseña demasiado corta se rechaza en el diálogo sin entrar", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a] } = await escenario(nuevaSesion, request, 1);
  await botonCanal(a!.page, canal.name).click();
  await expect(campoClave(a!.page)).toHaveAttribute("type", "password");
  await expect(campoClave(a!.page)).toHaveAttribute("autocomplete", "new-password");
  await campoClave(a!.page).fill("corta");
  await dialogo(a!.page).getByRole("button", { name: "Entrar" }).click();
  await expect(dialogo(a!.page)).toContainText("al menos 10 caracteres");
  await expect(panel(a!.page)).toHaveCount(0);
  await dialogo(a!.page).getByRole("button", { name: "Cancelar" }).click();
  await expect(dialogo(a!.page)).toHaveCount(0);
});

test("un canal normal sigue funcionando sin pedir contraseña ni mostrar candados", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a] } = await escenario(nuevaSesion, request, 1, false);
  await botonCanal(a!.page, canal.name).click();
  await expect(dialogo(a!.page)).toHaveCount(0);
  await expect(estado(a!.page)).toHaveText("Conectado", { timeout: 25_000 });
  await expect(a!.page.getByTestId("e2ee-lock")).toHaveCount(0);
  await expect(panel(a!.page).getByTestId("e2ee-status")).toHaveCount(0);
});

test("solo Admin+ ve la casilla de cifrado; un miembro no puede crear ni editar canales", async ({ nuevaSesion, request }) => {
  const { dueno, servidor, canal, miembros: [m] } = await escenario(nuevaSesion, request, 1, false);

  // Miembro: ni crear ni editar, así que no hay forma de llegar a la casilla.
  await expect(m!.page.getByRole("button", { name: "Crear canal de voz" })).toHaveCount(0);
  await expect(m!.page.getByRole("button", { name: `Renombrar ${canal.name}`, includeHidden: true })).toHaveCount(0);

  // Propietario: la casilla solo en canales de voz.
  const nombre = `cifrada-${sufijo()}`;
  await dueno.page.getByRole("button", { name: "Crear canal de voz" }).click();
  const casilla = dialogo(dueno.page).getByRole("checkbox", { name: "Cifrado de extremo a extremo (los participantes necesitan una contraseña compartida)" });
  await expect(casilla).toBeVisible();
  await dialogo(dueno.page).getByLabel("Tipo").selectOption("Text");
  await expect(casilla).toHaveCount(0);
  await dialogo(dueno.page).getByLabel("Tipo").selectOption("Voice");
  await dialogo(dueno.page).getByLabel("Nombre del canal").fill(nombre);
  await casilla.check();
  await dialogo(dueno.page).getByRole("button", { name: "Crear", exact: true }).click();
  await expect(dialogo(dueno.page)).toHaveCount(0);

  // Todos ven el candado del canal nuevo, también quien no es admin.
  await expect(botonCanal(dueno.page, nombre).getByTestId("e2ee-lock")).toBeVisible();
  await expect(botonCanal(m!.page, nombre).getByTestId("e2ee-lock")).toBeVisible();

  // Editar el canal normal: activar el cifrado muestra el aviso de desconexión y lo aplica a todos.
  await dueno.page.getByRole("button", { name: `Renombrar ${canal.name}`, includeHidden: true }).click();
  const casillaEditar = dialogo(dueno.page).getByRole("checkbox", { name: /Cifrado de extremo a extremo/ });
  await expect(casillaEditar).not.toBeChecked();
  await casillaEditar.check();
  await expect(dialogo(dueno.page)).toContainText("se desconectará a quienes estén ahora en el canal");
  await dialogo(dueno.page).getByRole("button", { name: "Guardar" }).click();
  await expect(botonCanal(m!.page, canal.name).getByTestId("e2ee-lock")).toBeVisible();
  void servidor;
});

test("cambiar el cifrado de un canal desconecta a quien está dentro y le pide la contraseña al volver", async ({ nuevaSesion, request }) => {
  const { dueno, canal, miembros: [a] } = await escenario(nuevaSesion, request, 1, false);
  await botonCanal(a!.page, canal.name).click();
  await expect(estado(a!.page)).toHaveText("Conectado", { timeout: 25_000 });

  await dueno.page.getByRole("button", { name: `Renombrar ${canal.name}`, includeHidden: true }).click();
  await dialogo(dueno.page).getByRole("checkbox", { name: /Cifrado de extremo a extremo/ }).check();
  await dialogo(dueno.page).getByRole("button", { name: "Guardar" }).click();

  await expect(estado(a!.page)).toHaveText("Desconectado", { timeout: 20_000 });
  await expect(panel(a!.page).getByRole("alert")).toContainText("cambiado el cifrado");
  await panel(a!.page).getByRole("button", { name: "Volver a entrar" }).click();
  await campoClave(a!.page).fill(CLAVE);
  await dialogo(a!.page).getByRole("button", { name: "Entrar" }).click();
  await expect(estado(a!.page)).toHaveText("Conectado", { timeout: 25_000 });
  await expect(panel(a!.page).getByTestId("e2ee-status")).toBeVisible();
});

test("«Ver» desde fuera de la sala en un canal cifrado pide la contraseña y se ve cifrado", async ({ nuevaSesion, request }) => {
  const { canal, miembros: [a, c] } = await escenario(nuevaSesion, request, 2);
  await animar(a!.page);
  await entrarCifrado(a!, canal.name, CLAVE);
  await botonCompartir(a!.page).click();
  await expect(botonCompartir(a!.page)).toHaveText("Dejar de compartir", { timeout: 20_000 });

  // C no está en la llamada: «Ver» abre el diálogo de contraseña en vez de entrar sin cifrar.
  const ver = fila(c!.page, canal.name, a!).getByRole("button", { name: /^Ver la transmisión/ });
  await expect(ver).toBeVisible({ timeout: 25_000 });
  await ver.click();
  await expect(dialogo(c!.page)).toBeVisible();
  await expect(panel(c!.page)).toHaveCount(0); // aún no hay sesión: nada se publica
  await campoClave(c!.page).fill(CLAVE);
  await campoClave(c!.page).press("Enter"); // Enter envía sin formulario
  await expect(estado(c!.page)).toHaveText("Conectado", { timeout: 25_000 });
  await expect(video(c!.page)).toBeVisible({ timeout: 25_000 });
  await expect.poll(() => reproduciendo(c!.page), { timeout: 30_000, intervals: [250, 500, 1000] }).toMatchObject({ avanza: true });
  await expect(fila(c!.page, canal.name, c!).getByTestId("e2ee-lock")).toBeVisible({ timeout: 25_000 });
  await expect(c!.page.getByTestId("decrypt-warning")).toHaveCount(0);
});

test("lo que llega sin cifrar a un canal cifrado se ignora: no se oye y se avisa", async ({ nuevaSesion, request }) => {
  const { servidor, canal, miembros: [a, b] } = await escenario(nuevaSesion, request, 2);

  // B se comporta como un cliente que cree que el canal es normal: se le reescribe el modo en la lista y en el token. Publica sin cifrar.
  await b!.page.route(`**/api/servers/${servidor.id}/channels`, async (route) => {
    const respuesta = await route.fetch();
    const canales = (await respuesta.json()) as Array<{ e2ee?: boolean }>;
    await route.fulfill({ response: respuesta, json: canales.map((c) => ({ ...c, e2ee: false })) });
  });
  await b!.page.route("**/voice/token", async (route) => {
    const respuesta = await route.fetch();
    await route.fulfill({ response: respuesta, json: { ...(await respuesta.json()), e2ee: false } });
  });
  await b!.page.reload();
  await expect(botonCanal(b!.page, canal.name)).toBeVisible();

  await entrarCifrado(a!, canal.name, CLAVE);
  await botonCanal(b!.page, canal.name).click();
  await expect(estado(b!.page)).toHaveText("Conectado", { timeout: 25_000 });

  // A ve el aviso y no reproduce el audio de B (nunca se suscribe a su pista sin cifrar).
  await expect(a!.page.getByTestId("plain-warning")).toContainText(`${b!.cuenta.displayName} emite sin cifrar: se ignora`, { timeout: 30_000 });
  await expect(fila(a!.page, canal.name, b!).getByTestId("not-encrypted")).toBeVisible();
  await expect(a!.page.locator("[data-voice-audio] audio")).toHaveCount(0);
  await expect(a!.page.getByTestId("decrypt-warning")).toHaveCount(0);
});

test("si el modo del canal cambió y la lista estaba desactualizada, no se conecta sin cifrar", async ({ nuevaSesion, request }) => {
  const { servidor, canal, miembros: [a] } = await escenario(nuevaSesion, request, 1);
  // La lista que ve el cliente dice que el canal es normal, pero el servidor lo tiene cifrado.
  await a!.page.route(`**/api/servers/${servidor.id}/channels`, async (route) => {
    const respuesta = await route.fetch();
    const canales = (await respuesta.json()) as Array<{ e2ee?: boolean }>;
    await route.fulfill({ response: respuesta, json: canales.map((c) => ({ ...c, e2ee: false })) });
  });
  await a!.page.reload();
  await botonCanal(a!.page, canal.name).click();
  await expect(estado(a!.page)).toHaveText("Desconectado", { timeout: 20_000 });
  await expect(panel(a!.page).getByRole("alert")).toContainText("cambiado el cifrado");
  await expect(a!.page.locator("[data-voice-audio] audio")).toHaveCount(0);
  // El reintento usa el modo real del servidor y pide la contraseña.
  await panel(a!.page).getByRole("button", { name: "Volver a entrar" }).click();
  await expect(campoClave(a!.page)).toBeVisible();
});
