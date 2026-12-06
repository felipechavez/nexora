import { cambiarRol, crearCanal, crearInvitacion, crearServidor, crearUsuario, expect, sufijo, test } from "./support";

test("un Admin crea, renombra y borra canales", async ({ nuevaSesion, request }) => {
  const propietario = await crearUsuario(request);
  const servidor = await crearServidor(request, propietario, `Canales ${sufijo()}`);
  const invitacion = await crearInvitacion(request, propietario, servidor.id);
  const admin = await nuevaSesion({ inviteCode: invitacion.code, prefijo: "admin" });
  await cambiarRol(request, propietario, servidor.id, admin.id, "Admin");
  const { page } = admin;
  const lateral = page.getByRole("complementary", { name: "Canales" });
  const dialogo = page.getByRole("dialog");

  await page.goto(`/servers/${servidor.id}`);
  const canal = `canal-${sufijo()}`;
  await page.getByRole("button", { name: "Crear canal de texto" }).click();
  await dialogo.getByLabel("Nombre del canal").fill(canal);
  await dialogo.getByRole("button", { name: "Crear", exact: true }).click();
  await expect(lateral.getByRole("link", { name: canal })).toBeVisible();

  const nuevoNombre = `renombrado-${sufijo()}`;
  // Las acciones de la fila solo se muestran al pasar el ratón (o con el foco dentro).
  await lateral.getByRole("listitem").filter({ hasText: canal }).hover();
  await page.getByRole("button", { name: `Renombrar ${canal}` }).click();
  await dialogo.getByLabel("Nuevo nombre").fill(nuevoNombre);
  await dialogo.getByRole("button", { name: "Guardar", exact: true }).click();
  await expect(lateral.getByRole("link", { name: nuevoNombre })).toBeVisible();
  await expect(lateral.getByRole("link", { name: canal })).toHaveCount(0);

  // El cambio está en la API, no solo en el estado local.
  await page.reload();
  await expect(lateral.getByRole("link", { name: nuevoNombre })).toBeVisible();

  await lateral.getByRole("listitem").filter({ hasText: nuevoNombre }).hover();
  await page.getByRole("button", { name: `Borrar ${nuevoNombre}` }).click();
  await dialogo.getByRole("button", { name: "Borrar canal", exact: true }).click();
  await expect(lateral.getByRole("link", { name: nuevoNombre })).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("heading", { name: servidor.name, level: 1 })).toBeVisible();
  await expect(lateral.getByRole("link", { name: nuevoNombre })).toHaveCount(0);
});

test("un Member no ve los controles de gestión de canales", async ({ nuevaSesion, request }) => {
  const propietario = await crearUsuario(request);
  const servidor = await crearServidor(request, propietario, `Solo lectura ${sufijo()}`);
  const canal = `canal-${sufijo()}`;
  await crearCanal(request, propietario, servidor.id, canal);
  const invitacion = await crearInvitacion(request, propietario, servidor.id);
  const miembro = await nuevaSesion({ inviteCode: invitacion.code, prefijo: "miembro" });
  const { page } = miembro;

  await page.goto(`/servers/${servidor.id}`);
  await expect(page.getByRole("complementary", { name: "Canales" }).getByRole("link", { name: canal })).toBeVisible();
  await expect(page.getByRole("button", { name: "Crear canal de texto" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Crear canal de voz" })).toHaveCount(0);
  // Los botones de fila están ocultos con CSS hasta el hover: includeHidden comprueba que no existen en el DOM.
  await expect(page.getByRole("button", { name: `Renombrar ${canal}`, includeHidden: true })).toHaveCount(0);
  await expect(page.getByRole("button", { name: `Borrar ${canal}`, includeHidden: true })).toHaveCount(0);
});
