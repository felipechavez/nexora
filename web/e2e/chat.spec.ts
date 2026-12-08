import { closeSync, ftruncateSync, mkdtempSync, openSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import type { APIRequestContext, Page } from "@playwright/test";
import { abrirMiembros, crearCanal, crearInvitacion, crearServidor, expect, sufijo, test, type Sesion, type Usuario } from "./support";

// Dos usuarios en dos contextos de navegador sobre un servidor desechable con dos canales de texto.

interface Escenario {
  a: Sesion;
  b: Sesion;
  serverId: string;
  canal: { id: string; name: string };
  otro: { id: string; name: string };
}

type NuevaSesion = (opciones?: { inviteCode?: string; prefijo?: string }) => Promise<Sesion>;

async function canalesDe(request: APIRequestContext, usuario: Usuario, serverId: string): Promise<{ id: string; name: string }[]> {
  const respuesta = await request.get(`/api/servers/${serverId}/channels`, { headers: { Authorization: `Bearer ${usuario.token}` } });
  return (await respuesta.json()) as { id: string; name: string }[];
}

async function escenario(nuevaSesion: NuevaSesion, request: APIRequestContext, abrir = true): Promise<Escenario> {
  const a = await nuevaSesion({ prefijo: "dueno" });
  const servidor = await crearServidor(request, a, `Chat ${sufijo()}`);
  const invitacion = await crearInvitacion(request, a, servidor.id);
  const b = await nuevaSesion({ inviteCode: invitacion.code, prefijo: "amigo" });
  const nombres = [`chat-${sufijo()}`, `otro-${sufijo()}`];
  for (const nombre of nombres) await crearCanal(request, a, servidor.id, nombre);
  const todos = await canalesDe(request, a, servidor.id);
  const canal = todos.find((c) => c.name === nombres[0])!;
  const otro = todos.find((c) => c.name === nombres[1])!;
  if (abrir) {
    for (const s of [a, b]) {
      await s.page.goto(`/servers/${servidor.id}/channels/${canal.id}`);
      await cajaDeMensaje(s.page, canal.name).waitFor();
    }
  }
  return { a, b, serverId: servidor.id, canal, otro };
}

const cajaDeMensaje = (page: Page, canal: string) => page.getByRole("textbox", { name: `Mensaje en ${canal}` });
const registro = (page: Page) => page.getByRole("log", { name: "Mensajes" });

async function enviar(page: Page, canal: string, texto: string): Promise<void> {
  const caja = cajaDeMensaje(page, canal);
  await caja.fill(texto);
  await caja.press("Enter");
}

// PNG de 1x1 píxel.
const PNG = Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==", "base64");

test("un mensaje llega en tiempo real al otro usuario y no se duplica en el emisor", async ({ nuevaSesion, request }) => {
  const { a, b, canal } = await escenario(nuevaSesion, request);
  const texto = `hola ${sufijo()}`;
  await enviar(a.page, canal.name, texto);

  await expect(registro(b.page).getByText(texto)).toBeVisible();
  await expect(registro(a.page).getByText(texto)).toHaveCount(1);
  await expect(registro(b.page).getByText(a.cuenta.displayName)).toBeVisible();

  // Shift+Enter hace un salto de línea en vez de enviar.
  const caja = cajaDeMensaje(a.page, canal.name);
  await caja.fill("primera");
  await caja.press("Shift+Enter");
  await caja.pressSequentially("segunda");
  await caja.press("Enter");
  await expect(registro(b.page).getByText("primera", { exact: false })).toContainText("segunda");
});

test("editar y borrar un mensaje se reflejan en el otro usuario", async ({ nuevaSesion, request }) => {
  const { a, b, canal } = await escenario(nuevaSesion, request);
  const texto = `original ${sufijo()}`;
  const editado = `editado ${sufijo()}`;
  await enviar(a.page, canal.name, texto);
  const propio = registro(a.page).getByRole("listitem").filter({ hasText: texto });
  await expect(registro(b.page).getByText(texto)).toBeVisible();
  // Quien no es el autor no puede editar.
  await expect(registro(b.page).getByRole("button", { name: "Editar mensaje" })).toHaveCount(0);

  await propio.hover();
  await propio.getByRole("button", { name: "Editar mensaje" }).click();
  const editor = a.page.getByRole("textbox", { name: "Editar mensaje" });
  await editor.fill("se descarta");
  await editor.press("Escape");
  await expect(registro(a.page).getByText(texto)).toBeVisible();

  await propio.hover();
  await propio.getByRole("button", { name: "Editar mensaje" }).click();
  await editor.fill(editado);
  await editor.press("Enter");
  await expect(registro(b.page).getByText(editado)).toBeVisible();
  await expect(registro(b.page).getByText("(editado)")).toBeVisible();

  const editadoA = registro(a.page).getByRole("listitem").filter({ hasText: editado });
  await editadoA.hover();
  await editadoA.getByRole("button", { name: "Borrar mensaje" }).click();
  await a.page.getByRole("dialog").getByRole("button", { name: "Borrar mensaje" }).click();
  await expect(registro(b.page).getByText("Este mensaje se ha eliminado.")).toBeVisible();
  await expect(registro(b.page).getByText(editado)).toHaveCount(0);
});

test("las acciones de mensaje se alcanzan con el teclado", async ({ nuevaSesion, request }) => {
  const { a, canal } = await escenario(nuevaSesion, request);
  const texto = `teclado ${sufijo()}`;
  await enviar(a.page, canal.name, texto);
  const propio = registro(a.page).getByRole("listitem").filter({ hasText: texto });
  await propio.getByRole("button", { name: "Editar mensaje" }).focus();
  await expect(propio.getByRole("button", { name: "Editar mensaje" })).toBeFocused();
  await expect(propio.getByRole("button", { name: "Editar mensaje" })).toHaveCSS("opacity", "1");
});

test("«escribiendo…» aparece en el otro usuario y desaparece al enviar", async ({ nuevaSesion, request }) => {
  const { a, b, canal } = await escenario(nuevaSesion, request);
  await cajaDeMensaje(b.page, canal.name).pressSequentially("estoy escr");
  await expect(a.page.getByText(`${b.cuenta.displayName} está escribiendo…`)).toBeVisible();
  await expect(b.page.getByText("está escribiendo…")).toHaveCount(0);

  await cajaDeMensaje(b.page, canal.name).press("Enter");
  await expect(a.page.getByText("está escribiendo…")).toHaveCount(0);
});

test("presencia: el otro usuario aparece en línea y pasa a desconectado al cerrar", async ({ nuevaSesion, request }) => {
  const { a, b } = await escenario(nuevaSesion, request);
  await abrirMiembros(a.page);
  const miembros = a.page.getByRole("complementary", { name: "Miembros" });
  const fila = miembros.getByRole("listitem").filter({ hasText: b.cuenta.displayName });
  await expect(fila.getByRole("img", { name: "En línea" })).toBeVisible();

  await b.context.close();
  await expect(fila.getByRole("img", { name: "Desconectado" })).toBeVisible({ timeout: 20_000 });
});

test("una mención crea la insignia en el canal y en el servidor, y se limpia al abrirlo", async ({ nuevaSesion, request }) => {
  const { a, b, serverId, canal, otro } = await escenario(nuevaSesion, request, false);
  await a.page.goto(`/servers/${serverId}/channels/${otro.id}`);
  await cajaDeMensaje(a.page, otro.name).waitFor();
  await b.page.goto(`/servers/${serverId}/channels/${canal.id}`);

  // Autocompletado: se escribe «@dueno», se elige al miembro y se envía.
  const caja = cajaDeMensaje(b.page, canal.name);
  await caja.pressSequentially("hola @dueno");
  await b.page.getByRole("option", { name: a.cuenta.displayName }).click();
  const marca = `mencion ${sufijo()}`;
  await caja.pressSequentially(marca);
  await caja.press("Enter");
  await expect(registro(b.page).getByText(`@${a.cuenta.displayName}`)).toBeVisible();

  const enlace = a.page.getByRole("complementary", { name: "Canales" }).getByRole("link", { name: new RegExp(canal.name) });
  await expect(enlace.getByTestId("mention-badge")).toContainText("@1");
  await expect(a.page.getByRole("navigation", { name: "Servidores" }).getByTestId("server-mention-badge")).toHaveText("1");
  await expect(a.page).toHaveTitle(/^\(1\) /);

  await enlace.click();
  await expect(registro(a.page).locator(".mention-me")).toHaveText(`@${a.cuenta.displayName}`);
  await expect(enlace.getByTestId("mention-badge")).toHaveCount(0);
  await expect(a.page.getByTestId("server-mention-badge")).toHaveCount(0);
});

test("subir una imagen y un archivo: el otro usuario ve la miniatura y el enlace de descarga", async ({ nuevaSesion, request }) => {
  const { a, b, canal } = await escenario(nuevaSesion, request);
  const nombre = `pixel-${sufijo()}.png`;
  await a.page.getByTestId("file-input").setInputFiles([
    { name: nombre, mimeType: "image/png", buffer: PNG },
    { name: "nota.txt", mimeType: "text/plain", buffer: Buffer.from("contenido de prueba") },
  ]);
  await expect(a.page.getByRole("list", { name: "Archivos adjuntos" }).getByText("Listo")).toHaveCount(2);
  await cajaDeMensaje(a.page, canal.name).press("Enter");

  const imagen = registro(b.page).getByRole("img", { name: nombre });
  await expect(imagen).toBeVisible();
  await expect.poll(() => imagen.evaluate((el: HTMLImageElement) => el.naturalWidth)).toBeGreaterThan(0);
  await expect(registro(b.page).getByRole("button", { name: /Descargar nota\.txt/ })).toBeVisible();
  await expect(registro(a.page).getByRole("img", { name: nombre })).toBeVisible();
});

test("un archivo demasiado grande se rechaza en el cliente", async ({ nuevaSesion, request }) => {
  const { a } = await escenario(nuevaSesion, request);
  // Archivo disperso en disco (26 MB lógicos, casi ningún byte real): el cliente solo mira `file.size`, así que no hace
  // falta reservar 26 MB de memoria en el worker con un Buffer. Playwright recibe la ruta y no lo lee entero.
  const dir = mkdtempSync(join(tmpdir(), "nexora-e2e-"));
  const ruta = join(dir, "enorme.bin");
  const fd = openSync(ruta, "w");
  try {
    ftruncateSync(fd, 26 * 1024 * 1024);
  } finally {
    closeSync(fd);
  }
  try {
    await a.page.getByTestId("file-input").setInputFiles(ruta);
    await expect(a.page.getByRole("alert").getByText(/supera el máximo de 25 MB/)).toBeVisible();
    await expect(a.page.getByRole("list", { name: "Archivos adjuntos" })).toHaveCount(0);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("un usuario expulsado sale del servidor con un aviso y deja de recibir mensajes", async ({ nuevaSesion, request }) => {
  const { a, b, serverId, canal } = await escenario(nuevaSesion, request);
  const recibidos: string[] = [];
  b.page.on("websocket", (ws) => ws.on("framereceived", (f) => recibidos.push(String(f.payload))));
  await b.page.reload();
  await cajaDeMensaje(b.page, canal.name).waitFor();

  const antes = `antes ${sufijo()}`;
  await enviar(a.page, canal.name, antes);
  await expect(registro(b.page).getByText(antes)).toBeVisible();

  const respuesta = await request.delete(`/api/servers/${serverId}/members/${b.id}`, { headers: { Authorization: `Bearer ${a.token}` } });
  expect(respuesta.ok()).toBe(true);
  await expect(b.page.getByText(/Te han expulsado del servidor/)).toBeVisible();
  await expect(b.page).toHaveURL(/\/$/);

  const despues = `despues ${sufijo()}`;
  await enviar(a.page, canal.name, despues);
  await expect(registro(a.page).getByText(despues)).toBeVisible();
  await b.page.waitForTimeout(1500);
  expect(recibidos.some((p) => p.includes(despues))).toBe(false);
  expect(recibidos.some((p) => p.includes(antes))).toBe(true);
});
