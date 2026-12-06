import { codigoBase, expect, nuevaCuenta, registrarPorUi, sufijo, test } from "./support";

test("registro, crear servidor y crear canal de texto", async ({ page }) => {
  await registrarPorUi(page, nuevaCuenta(), codigoBase());

  const servidor = `Servidor ${sufijo()}`;
  await page.getByRole("button", { name: "Crear servidor" }).click();
  await page.getByLabel("Nombre del servidor").fill(servidor);
  await page.getByRole("button", { name: "Crear", exact: true }).click();
  await expect(page.getByRole("heading", { name: servidor, level: 1 })).toBeVisible();

  const canal = `canal-${sufijo()}`;
  await page.getByRole("button", { name: "Crear canal de texto" }).click();
  await page.getByLabel("Nombre del canal").fill(canal);
  await page.getByRole("button", { name: "Crear", exact: true }).click();
  await expect(page.getByRole("complementary", { name: "Canales" }).getByRole("link", { name: canal })).toBeVisible();
});

test("invitación: un segundo usuario entra al servidor y aparece en miembros", async ({ nuevaSesion, browser }) => {
  const anfitrion = await nuevaSesion({ prefijo: "anfitrion" });
  const { page } = anfitrion;

  const servidor = `Invitados ${sufijo()}`;
  await page.getByRole("button", { name: "Crear servidor" }).click();
  await page.getByLabel("Nombre del servidor").fill(servidor);
  await page.getByRole("button", { name: "Crear", exact: true }).click();
  await expect(page.getByRole("heading", { name: servidor, level: 1 })).toBeVisible();

  await page.getByRole("link", { name: "Ajustes" }).click();
  await page.getByRole("button", { name: "Crear invitación" }).click();
  const enlace = await page.getByLabel("Enlace de invitación").inputValue();
  const codigo = new URL(enlace).pathname.split("/").pop() ?? "";
  expect(codigo).not.toBe("");

  // Segundo usuario en otro contexto: el enlace /invite/<código> lo registra y acepta la invitación.
  const contexto = await browser.newContext();
  try {
    const invitado = nuevaCuenta("invitado");
    const otra = await contexto.newPage();
    await otra.goto(`/invite/${codigo}`);
    await otra.getByLabel("Correo electrónico").fill(invitado.email);
    await otra.getByLabel("Nombre visible").fill(invitado.displayName);
    await otra.getByLabel("Contraseña").fill(invitado.password);
    await otra.getByRole("button", { name: "Crear cuenta" }).click();
    await expect(otra.getByRole("heading", { name: servidor, level: 1 })).toBeVisible();

    await page.reload();
    await expect(page.getByRole("list").filter({ hasText: invitado.displayName })).toBeVisible();
  } finally {
    await contexto.close();
  }
});
