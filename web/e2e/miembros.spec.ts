import { crearInvitacion, crearServidor, crearUsuario, expect, servidoresDe, sufijo, test } from "./support";

// Cada prueba crea su propio servidor desechable: no dependen entre sí ni acumulan datos en el servidor base.

test("roles: el propietario promueve a Admin y lo devuelve a Miembro, y la interfaz se adapta", async ({ nuevaSesion, request }) => {
  const propietario = await nuevaSesion({ prefijo: "dueno" });
  const servidor = await crearServidor(request, propietario, `Roles ${sufijo()}`);
  const invitacion = await crearInvitacion(request, propietario, servidor.id);
  const admin = await nuevaSesion({ inviteCode: invitacion.code, prefijo: "admin" });
  const rutaAjustes = `/servers/${servidor.id}/settings`;
  const selector = propietario.page.getByLabel(`Rol de ${admin.cuenta.displayName}`);

  await propietario.page.goto(rutaAjustes);
  await expect(propietario.page.getByText("Tu rol: Propietario")).toBeVisible();
  // El propietario no puede abandonar su servidor y sí borrarlo.
  await expect(propietario.page.getByRole("button", { name: "Abandonar servidor" })).toHaveCount(0);
  await expect(propietario.page.getByRole("button", { name: "Borrar servidor" })).toBeVisible();

  // Owner -> Admin
  await expect(selector).toHaveValue("Member");
  await selector.selectOption("Admin");
  await propietario.page.reload();
  await expect(selector).toHaveValue("Admin");

  await admin.page.goto(rutaAjustes);
  await expect(admin.page.getByText("Tu rol: Administrador")).toBeVisible();
  await expect(admin.page.getByRole("button", { name: "Crear invitación" })).toBeVisible();
  await expect(admin.page.getByLabel(/^Rol de /)).toHaveCount(0);
  await expect(admin.page.getByRole("button", { name: "Borrar servidor" })).toHaveCount(0);
  await expect(admin.page.getByRole("button", { name: "Abandonar servidor" })).toBeVisible();

  // Admin -> Member
  await selector.selectOption("Member");
  await propietario.page.reload();
  await expect(selector).toHaveValue("Member");

  await admin.page.reload();
  await expect(admin.page.getByText("Tu rol: Miembro")).toBeVisible();
  await expect(admin.page.getByRole("button", { name: "Crear invitación" })).toHaveCount(0);
});

test("el propietario expulsa a un miembro", async ({ nuevaSesion, request }) => {
  const propietario = await nuevaSesion({ prefijo: "dueno" });
  const servidor = await crearServidor(request, propietario, `Expulsar ${sufijo()}`);
  const invitacion = await crearInvitacion(request, propietario, servidor.id);
  const miembro = await crearUsuario(request, invitacion.code, "expulsado");
  const { page } = propietario;
  // El registro de moderación también nombra al expulsado: la comprobación es sobre la lista de miembros.
  const miembros = page.getByRole("region", { name: "Miembros" });

  await page.goto(`/servers/${servidor.id}/settings`);
  await expect(miembros.getByText(miembro.cuenta.displayName)).toBeVisible();
  await page.getByRole("button", { name: `Expulsar a ${miembro.cuenta.displayName}` }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Expulsar", exact: true }).click();

  await expect(miembros.getByText(miembro.cuenta.displayName)).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("heading", { name: "Miembros" })).toBeVisible();
  await expect(page.getByTestId("moderation-entry").filter({ hasText: `expulsó a ${miembro.cuenta.displayName}` })).toBeVisible();
  await expect(miembros.getByText(miembro.cuenta.displayName)).toHaveCount(0);
  expect(await servidoresDe(request, miembro)).toEqual([]);
});

test("un miembro que no es propietario abandona el servidor", async ({ nuevaSesion, request }) => {
  const propietario = await crearUsuario(request);
  const servidor = await crearServidor(request, propietario, `Abandonar ${sufijo()}`);
  const invitacion = await crearInvitacion(request, propietario, servidor.id);
  const miembro = await nuevaSesion({ inviteCode: invitacion.code, prefijo: "sale" });
  const { page } = miembro;

  await page.goto(`/servers/${servidor.id}/settings`);
  await page.getByRole("button", { name: "Abandonar servidor" }).click();
  await page.getByRole("dialog").getByRole("button", { name: "Abandonar", exact: true }).click();

  await expect(page).toHaveURL(/\/$/);
  await expect(page.getByText("Todavía no perteneces a ningún servidor")).toBeVisible();
  expect(await servidoresDe(request, miembro)).toEqual([]);
});
