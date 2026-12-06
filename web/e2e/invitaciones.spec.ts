import { aceptarInvitacion, crearInvitacion, crearServidor, crearUsuario, expect, servidoresDe, sufijo, test } from "./support";

test("revocar una invitación la quita de la lista y deja de funcionar", async ({ nuevaSesion, request }) => {
  const propietario = await nuevaSesion({ prefijo: "revoca" });
  const { page } = propietario;
  const servidor = await crearServidor(request, propietario, `Revocar ${sufijo()}`);
  const ajeno = await crearUsuario(request);

  await page.goto(`/servers/${servidor.id}/settings`);
  await page.getByRole("button", { name: "Crear invitación" }).click();
  const enlace = await page.getByLabel("Enlace de invitación").inputValue();
  const codigo = new URL(enlace).pathname.split("/").pop() ?? "";
  expect(codigo).not.toBe("");

  await page.getByRole("button", { name: "Revocar", exact: true }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Revocar", exact: true }).click();

  await expect(page.getByText("No hay invitaciones activas.")).toBeVisible();
  await expect(page.getByLabel("Enlace de invitación")).toHaveCount(0);
  expect(await aceptarInvitacion(request, ajeno, codigo)).toBeGreaterThanOrEqual(400);
  expect(await servidoresDe(request, ajeno)).toEqual([]);
});

test("/invite/:código con sesión iniciada acepta la invitación y abre el servidor", async ({ nuevaSesion, request }) => {
  const propietario = await crearUsuario(request);
  const servidor = await crearServidor(request, propietario, `Acepta ${sufijo()}`);
  const invitacion = await crearInvitacion(request, propietario, servidor.id);

  const invitado = await nuevaSesion({ prefijo: "acepta" });
  await invitado.page.goto(`/invite/${invitacion.code}`);

  await expect(invitado.page).toHaveURL(new RegExp(`/servers/${servidor.id}$`));
  await expect(invitado.page.getByRole("heading", { name: servidor.name, level: 1 })).toBeVisible();
  expect((await servidoresDe(request, invitado)).map((s) => s.id)).toContain(servidor.id);
});

test("/invite/:código inválido muestra un error visible", async ({ nuevaSesion }) => {
  const { page } = await nuevaSesion({ prefijo: "invalida" });
  await page.goto(`/invite/no-existe-${sufijo()}`);

  await expect(page.getByRole("alert")).toBeVisible();
  await expect(page.getByRole("link", { name: "Volver al inicio" })).toBeVisible();
  await expect(page).toHaveURL(/\/invite\//);
});

test("/invite/:código agotada muestra un error visible", async ({ nuevaSesion, request }) => {
  const propietario = await crearUsuario(request);
  const servidor = await crearServidor(request, propietario, `Agotada ${sufijo()}`);
  const invitacion = await crearInvitacion(request, propietario, servidor.id, 1);
  // El primer uso agota la invitación (registro con el código).
  await crearUsuario(request, invitacion.code);

  const { page } = await nuevaSesion({ prefijo: "tarde" });
  await page.goto(`/invite/${invitacion.code}`);

  await expect(page.getByRole("alert")).toBeVisible();
  await expect(page.getByRole("link", { name: "Volver al inicio" })).toBeVisible();
});
