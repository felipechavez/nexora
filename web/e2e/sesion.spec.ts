import { crearUsuario, expect, nuevaCuenta, sufijo, test } from "./support";

test("la sesión se restaura al recargar", async ({ nuevaSesion }) => {
  const { page, cuenta } = await nuevaSesion({ prefijo: "recarga" });

  await page.reload();
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();
  await expect(page.locator(".rail-user")).toContainText(cuenta.displayName);
  await expect(page).not.toHaveURL(/\/login/);

  // También en una ruta interna: no vuelve a /login ni pierde la ruta.
  await page.getByRole("button", { name: "Crear servidor" }).click();
  await page.getByLabel("Nombre del servidor").fill(`Recarga ${sufijo()}`);
  await page.getByRole("button", { name: "Crear", exact: true }).click();
  await expect(page).toHaveURL(/\/servers\//);
  const ruta = new URL(page.url()).pathname;
  await page.reload();
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();
  expect(new URL(page.url()).pathname).toBe(ruta);
});

test("varias pestañas del mismo contexto renuevan a la vez sin perder la sesión", async ({ nuevaSesion }) => {
  const { page: primera, context } = await nuevaSesion({ prefijo: "pestanas" });
  const segunda = await context.newPage();
  await segunda.goto("/");
  await expect(segunda.getByRole("navigation", { name: "Servidores" })).toBeVisible();

  // Cada recarga dispara un refresh en ambas pestañas con la misma cookie. Sin navigator.locks la API vería
  // una reutilización de la cookie y revocaría toda la familia de tokens.
  for (let i = 0; i < 3; i++) {
    await Promise.all([primera.reload(), segunda.reload()]);
    await expect(primera.getByRole("navigation", { name: "Servidores" })).toBeVisible();
    await expect(segunda.getByRole("navigation", { name: "Servidores" })).toBeVisible();
    await expect(primera).not.toHaveURL(/\/login/);
    await expect(segunda).not.toHaveURL(/\/login/);
  }

  // Una pestaña nueva sigue pudiendo restaurar la sesión: la familia de tokens no se revocó.
  const tercera = await context.newPage();
  await tercera.goto("/");
  await expect(tercera.getByRole("navigation", { name: "Servidores" })).toBeVisible();
});

test("cerrar sesión revoca la cookie: recargar o abrir / lleva a /login y se puede volver a entrar", async ({ nuevaSesion, baseURL, playwright }) => {
  const { page, cuenta, context } = await nuevaSesion({ prefijo: "salida" });
  // La cookie de refresh tal como estaba antes de salir: el servidor debe rechazarla aunque se presente de nuevo.
  const cookies = await context.cookies();
  expect(cookies.length).toBeGreaterThan(0);
  const cabeceraCookie = cookies.map((c) => `${c.name}=${c.value}`).join("; ");

  await page.getByRole("button", { name: "Salir" }).click();
  await expect(page).toHaveURL(/\/login$/);

  const limpio = await playwright.request.newContext({ baseURL });
  try {
    expect((await limpio.post("/api/auth/refresh", { headers: { Cookie: cabeceraCookie } })).status()).toBe(401);
  } finally {
    await limpio.dispose();
  }

  // Misma página y misma cookie (ya revocada): el refresh debe fallar con 401 y no restaurar la sesión.
  const refrescoIr = page.waitForResponse((r) => r.url().endsWith("/api/auth/refresh"));
  await page.goto("/");
  expect((await refrescoIr).status()).toBe(401);
  await expect(page.getByRole("heading", { name: "Iniciar sesión" })).toBeVisible();
  await expect(page).toHaveURL(/\/login$/);

  const refrescoRecarga = page.waitForResponse((r) => r.url().endsWith("/api/auth/refresh"));
  await page.reload();
  expect((await refrescoRecarga).status()).toBe(401);
  await expect(page.getByRole("heading", { name: "Iniciar sesión" })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Servidores" })).toHaveCount(0);

  await page.getByLabel("Correo electrónico").fill(cuenta.email);
  await page.getByLabel("Contraseña").fill(cuenta.password);
  await page.getByRole("button", { name: "Entrar" }).click();
  await expect(page.getByRole("navigation", { name: "Servidores" })).toBeVisible();
});

test("ruta protegida sin sesión redirige a /login", async ({ page }) => {
  await page.goto("/");
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole("heading", { name: "Iniciar sesión" })).toBeVisible();
});

test("login con credenciales incorrectas muestra un error y no inicia sesión", async ({ page, request }) => {
  const usuario = await crearUsuario(request);

  await page.goto("/login");
  await page.getByLabel("Correo electrónico").fill(usuario.cuenta.email);
  await page.getByLabel("Contraseña").fill(nuevaCuenta().password);
  await page.getByRole("button", { name: "Entrar" }).click();

  await expect(page.getByRole("alert")).toBeVisible();
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole("navigation", { name: "Servidores" })).toHaveCount(0);
});

test("registro sin invitación con usuarios existentes muestra un error", async ({ page }) => {
  const cuenta = nuevaCuenta("sinInvitacion");
  await page.goto("/register");
  await page.getByLabel("Correo electrónico").fill(cuenta.email);
  await page.getByLabel("Nombre visible").fill(cuenta.displayName);
  await page.getByLabel("Contraseña").fill(cuenta.password);
  await page.getByRole("button", { name: "Crear cuenta" }).click();

  // Según la API el error llega como alerta general o como error del campo del código.
  await expect(page.locator('[role="alert"], .field-error').first()).toBeVisible();
  await expect(page).toHaveURL(/\/register$/);
  await expect(page.getByRole("navigation", { name: "Servidores" })).toHaveCount(0);
});
