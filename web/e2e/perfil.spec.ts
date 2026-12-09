import { deflateSync } from "node:zlib";
import type { APIRequestContext, Page } from "@playwright/test";
import { abrirMiembros, crearCanal, crearInvitacion, crearServidor, expect, nuevaCuenta, secretoAleatorio, sufijo, test, type Sesion } from "./support";

// Perfil y cuenta (configuración de usuario): renombrar, avatar, contraseña, cerrar todas las sesiones y borrar la cuenta.
// Cada prueba usa dos usuarios en contextos de navegador distintos sobre un servidor desechable: el propietario observa
// y el miembro cambia su perfil. Las esperas son siempre sobre el estado visible.

type NuevaSesion = (opciones?: { inviteCode?: string; prefijo?: string }) => Promise<Sesion>;

interface Escenario {
  /** Propietario del servidor compartido: observa los cambios del miembro sin recargar. */
  observador: Sesion;
  /** Miembro (no propietario) que cambia su perfil. */
  usuario: Sesion;
  serverId: string;
  canal: { id: string; name: string };
}

const cajaDeMensaje = (page: Page, canal: string) => page.getByRole("textbox", { name: `Mensaje en ${canal}` });
const registro = (page: Page) => page.getByRole("log", { name: "Mensajes" });
const autores = (page: Page) => registro(page).locator(".message-author");
const filaDeMiembro = (page: Page, nombre: string) => page.getByRole("complementary", { name: "Miembros" }).locator(".member-row").filter({ hasText: nombre });

/** Servidor con un canal de texto, su propietario y un miembro, ambos con la página del canal abierta. */
async function escenario(nuevaSesion: NuevaSesion, request: APIRequestContext): Promise<Escenario> {
  const observador = await nuevaSesion({ prefijo: "dueno" });
  const servidor = await crearServidor(request, observador, `Perfil ${sufijo()}`);
  const invitacion = await crearInvitacion(request, observador, servidor.id);
  const usuario = await nuevaSesion({ inviteCode: invitacion.code, prefijo: "perfil" });
  const nombre = `canal-${sufijo()}`;
  await crearCanal(request, observador, servidor.id, nombre);
  const respuesta = await request.get(`/api/servers/${servidor.id}/channels`, { headers: { Authorization: `Bearer ${observador.token}` } });
  const canal = ((await respuesta.json()) as { id: string; name: string }[]).find((c) => c.name === nombre)!;
  for (const s of [observador, usuario]) {
    await s.page.goto(`/servers/${servidor.id}/channels/${canal.id}`);
    await cajaDeMensaje(s.page, canal.name).waitFor();
  }
  return { observador, usuario, serverId: servidor.id, canal };
}

async function enviar(page: Page, canal: string, texto: string): Promise<void> {
  const caja = cajaDeMensaje(page, canal);
  await caja.fill(texto);
  await caja.press("Enter");
}

/** PNG de 8x8 píxeles generado en la prueba (sin binarios en el repositorio). */
function pngMinimo(): Buffer {
  const tabla = Array.from({ length: 256 }, (_, n) => {
    let c = n;
    for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    return c >>> 0;
  });
  const crc32 = (datos: Buffer) => {
    let c = 0xffffffff;
    for (const byte of datos) c = tabla[(c ^ byte) & 0xff]! ^ (c >>> 8);
    return (c ^ 0xffffffff) >>> 0;
  };
  const trozo = (tipo: string, datos: Buffer) => {
    const cuerpo = Buffer.concat([Buffer.from(tipo, "ascii"), datos]);
    const largo = Buffer.alloc(4);
    largo.writeUInt32BE(datos.length);
    const suma = Buffer.alloc(4);
    suma.writeUInt32BE(crc32(cuerpo));
    return Buffer.concat([largo, cuerpo, suma]);
  };
  const ancho = 8;
  const cabecera = Buffer.alloc(13);
  cabecera.writeUInt32BE(ancho, 0);
  cabecera.writeUInt32BE(ancho, 4);
  cabecera[8] = 8; // profundidad
  cabecera[9] = 2; // color RGB
  const filas = Buffer.alloc(ancho * (1 + ancho * 3));
  for (let y = 0; y < ancho; y++) {
    const inicio = y * (1 + ancho * 3);
    for (let x = 0; x < ancho; x++) {
      filas[inicio + 1 + x * 3] = 40 + x * 20;
      filas[inicio + 2 + x * 3] = 200 - y * 20;
      filas[inicio + 3 + x * 3] = 120;
    }
  }
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    trozo("IHDR", cabecera),
    trozo("IDAT", deflateSync(filas)),
    trozo("IEND", Buffer.alloc(0)),
  ]);
}

async function iniciarSesionPorUi(page: Page, correo: string, password: string): Promise<void> {
  await page.goto("/login");
  await page.getByLabel("Correo electrónico").fill(correo);
  await page.getByLabel("Contraseña").fill(password);
  await page.getByRole("button", { name: "Entrar" }).click();
}

test("renombrar: el otro cliente ve el nombre nuevo sin recargar y el rail lo refleja", async ({ nuevaSesion, request }) => {
  const { observador, usuario, canal } = await escenario(nuevaSesion, request);
  await abrirMiembros(observador.page);
  await enviar(usuario.page, canal.name, "hola desde el perfil");
  await expect(autores(observador.page).filter({ hasText: usuario.cuenta.displayName })).toHaveCount(1);

  await usuario.page.getByRole("link", { name: "Configuración de usuario" }).click();
  await expect(usuario.page).toHaveURL(/\/settings\/account$/);
  const nuevoNombre = `Renombrado ${sufijo()}`;
  const campo = usuario.page.getByLabel("Nombre visible", { exact: true });
  await campo.fill(nuevoNombre);
  await usuario.page.getByRole("button", { name: "Guardar nombre" }).click();
  await expect(usuario.page.getByText("Nombre actualizado.")).toBeVisible();
  await expect(usuario.page.locator(".rail-user")).toContainText(nuevoNombre);

  // El observador no recarga: el evento UserUpdated actualiza mensajes y cajón de miembros.
  await expect(autores(observador.page).filter({ hasText: nuevoNombre })).toHaveCount(1);
  await expect(filaDeMiembro(observador.page, nuevoNombre)).toHaveCount(1);
  await expect(filaDeMiembro(observador.page, usuario.cuenta.displayName)).toHaveCount(0);
});

test("avatar: se sube un PNG y se ve en el rail y en el otro cliente; quitarlo vuelve a la inicial", async ({ nuevaSesion, request }) => {
  const { observador, usuario } = await escenario(nuevaSesion, request);
  await abrirMiembros(observador.page);
  const imagenEnCajon = filaDeMiembro(observador.page, usuario.cuenta.displayName).locator("img.avatar-img");
  await expect(imagenEnCajon).toHaveCount(0);

  await usuario.page.goto("/settings/account");
  await usuario.page.getByLabel("Archivo de avatar").setInputFiles({ name: "avatar.png", mimeType: "image/png", buffer: pngMinimo() });
  await expect(usuario.page.getByRole("img", { name: "Vista previa del avatar" })).toBeVisible();
  await usuario.page.getByRole("button", { name: "Guardar avatar" }).click();
  await expect(usuario.page.getByRole("button", { name: "Quitar avatar" })).toBeVisible();

  const imagenEnRail = usuario.page.locator(".rail-profile img.avatar-img");
  await expect(imagenEnRail).toBeVisible();
  await expect.poll(() => imagenEnRail.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth > 0)).toBe(true);
  await expect(imagenEnCajon).toBeVisible();
  await expect.poll(() => imagenEnCajon.evaluate((img: HTMLImageElement) => img.complete && img.naturalWidth > 0)).toBe(true);

  await usuario.page.getByRole("button", { name: "Quitar avatar" }).click();
  await expect(usuario.page.locator(".rail-profile img.avatar-img")).toHaveCount(0);
  await expect(imagenEnCajon).toHaveCount(0);
});

test("cambiar la contraseña mantiene la sesión; la antigua deja de servir y la nueva permite volver a entrar", async ({ nuevaSesion }) => {
  const { page, cuenta } = await nuevaSesion({ prefijo: "clave" });
  const nueva = secretoAleatorio();

  await page.goto("/settings/account");
  await page.getByLabel("Contraseña actual", { exact: true }).fill(cuenta.password);
  await page.getByLabel("Contraseña nueva", { exact: true }).fill(nueva);
  await page.getByLabel("Repite la contraseña nueva", { exact: true }).fill(nueva);
  await page.getByRole("button", { name: "Cambiar contraseña" }).click();
  await expect(page.getByText(/Contraseña cambiada/)).toBeVisible();
  // La sesión que cambió la contraseña sigue activa con el token nuevo.
  await page.reload();
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();

  await page.getByRole("button", { name: "Salir" }).click();
  await expect(page).toHaveURL(/\/login$/);

  await iniciarSesionPorUi(page, cuenta.email, cuenta.password);
  await expect(page.getByRole("alert")).toBeVisible();
  await expect(page).toHaveURL(/\/login$/);

  await iniciarSesionPorUi(page, cuenta.email, nueva);
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();
});

test("una contraseña actual errónea se muestra en el campo y no cierra la sesión", async ({ nuevaSesion }) => {
  const { page } = await nuevaSesion({ prefijo: "claveMala" });

  await page.goto("/settings/account");
  const nueva = secretoAleatorio();
  await page.getByLabel("Contraseña actual", { exact: true }).fill(secretoAleatorio());
  await page.getByLabel("Contraseña nueva", { exact: true }).fill(nueva);
  await page.getByLabel("Repite la contraseña nueva", { exact: true }).fill(nueva);
  await page.getByRole("button", { name: "Cambiar contraseña" }).click();

  await expect(page.locator(".field-error, [role=\"alert\"]").first()).toBeVisible();
  await expect(page).toHaveURL(/\/settings\/account$/);
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();
});

test("cerrar todas las sesiones lleva a /login en ambas páginas", async ({ nuevaSesion }) => {
  const { page, context, cuenta } = await nuevaSesion({ prefijo: "sesiones" });
  const segunda = await context.newPage();
  await segunda.goto("/");
  await expect(segunda.getByRole("navigation", { name: "Servidores" })).toBeVisible();

  await page.goto("/settings/sessions");
  await page.getByRole("button", { name: "Cerrar todas las sesiones" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Cerrar todas las sesiones" }).click();

  await expect(page).toHaveURL(/\/login$/);
  // La otra página pierde el token (el hub se cierra y el refresh falla) y vuelve a /login sin intervención.
  await expect(segunda).toHaveURL(/\/login$/, { timeout: 20_000 });
  await expect(segunda.getByRole("navigation", { name: "Servidores" })).toHaveCount(0);

  // La cuenta sigue existiendo: se puede volver a entrar.
  await iniciarSesionPorUi(page, cuenta.email, cuenta.password);
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();
});

test("borrar la cuenta: bloqueada siendo propietario; tras borrar el servidor se elimina, el login falla y el otro ve «Usuario eliminado»", async ({ nuevaSesion, request }) => {
  test.setTimeout(90_000);
  const { observador, usuario, canal, serverId } = await escenario(nuevaSesion, request);
  await abrirMiembros(observador.page);
  await enviar(usuario.page, canal.name, "mensaje que debe conservarse");
  await expect(autores(observador.page).filter({ hasText: usuario.cuenta.displayName })).toHaveCount(1);

  // El usuario es propietario de otro servidor: el borrado queda bloqueado con enlace a sus ajustes.
  const propio = await crearServidor(request, usuario, `Propio ${sufijo()}`);
  const { page } = usuario;
  await page.goto("/settings/danger");
  const borrar = page.getByRole("button", { name: "Eliminar mi cuenta" });
  await expect(borrar).toBeDisabled();
  const enlace = page.locator(".owned-servers").getByRole("link", { name: propio.name });
  await expect(enlace).toBeVisible();

  // Borra el servidor propio desde sus ajustes.
  await enlace.click();
  await expect(page).toHaveURL(new RegExp(`/servers/${propio.id}/settings`));
  await page.getByRole("button", { name: "Borrar servidor" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Borrar servidor" }).click();
  await expect(page).not.toHaveURL(new RegExp(propio.id));

  // Sin servidores propios: se habilita con la contraseña y la confirmación exacta.
  await page.goto("/settings/danger");
  await page.getByLabel("Contraseña", { exact: true }).fill(usuario.cuenta.password);
  await page.getByLabel("Escribe ELIMINAR para confirmar").fill("eliminar");
  await expect(borrar).toBeDisabled();
  await page.getByLabel("Escribe ELIMINAR para confirmar").fill("ELIMINAR");
  await expect(borrar).toBeEnabled();
  await borrar.click();
  await expect(page).toHaveURL(/\/login$/);

  // El login ya no funciona.
  await iniciarSesionPorUi(page, usuario.cuenta.email, usuario.cuenta.password);
  await expect(page.getByRole("alert")).toBeVisible();
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole("navigation", { name: "Servidores" })).toHaveCount(0);

  // El otro cliente, sin recargar, ve el mensaje con el autor anonimizado y al usuario fuera del cajón.
  await expect(autores(observador.page).filter({ hasText: "Usuario eliminado" })).toHaveCount(1);
  await expect(filaDeMiembro(observador.page, usuario.cuenta.displayName)).toHaveCount(0);

  // El correo queda libre: se puede registrar de nuevo con una invitación (el registro la exige).
  const invitacion = await crearInvitacion(request, observador, serverId);
  const alta = await request.post("/api/auth/register", {
    data: { email: usuario.cuenta.email, displayName: nuevaCuenta("nuevo").displayName, password: secretoAleatorio(), inviteCode: invitacion.code },
  });
  expect(alta.ok()).toBe(true);
});
