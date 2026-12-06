import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { CAPTURAS_DIR, codigoBase, expect, nuevaCuenta, registrarPorUi, sufijo, test } from "./support";

// Recorre las pantallas principales y guarda capturas de página completa en web/e2e-capturas/
// (ignorada por git) y como adjuntos del informe, para ver cómo va quedando la app.
test("capturas de las pantallas principales", async ({ page }, testInfo) => {
  mkdirSync(CAPTURAS_DIR, { recursive: true });
  async function capturar(nombre: string) {
    const ruta = join(CAPTURAS_DIR, `${nombre}.png`);
    const original = page.viewportSize();
    // El layout tiene scroll interno: se amplía el viewport para que quepa el contenido del contenedor que desborda.
    const extra = await page.evaluate(() =>
      Math.max(0, ...[...document.querySelectorAll<HTMLElement>("body *")].map((el) => {
        const { overflowY } = getComputedStyle(el);
        return overflowY === "auto" || overflowY === "scroll" ? el.scrollHeight - el.clientHeight : 0;
      })),
    );
    if (original && extra > 0) await page.setViewportSize({ width: original.width, height: original.height + extra });
    await page.screenshot({ path: ruta, fullPage: true });
    if (original) await page.setViewportSize(original);
    await testInfo.attach(nombre, { path: ruta, contentType: "image/png" });
  }

  await page.goto("/login");
  await expect(page.getByRole("heading", { name: "Iniciar sesión" })).toBeVisible();
  await capturar("01-login");

  await page.goto("/register");
  await expect(page.getByRole("heading", { name: "Crear cuenta" })).toBeVisible();
  await capturar("02-registro");

  await registrarPorUi(page, nuevaCuenta("capturas"), codigoBase());
  await capturar("03-inicio-con-sesion");

  const servidor = `Comunidad ${sufijo()}`;
  await page.getByRole("button", { name: "Crear servidor" }).click();
  await page.getByLabel("Nombre del servidor").fill(servidor);
  await capturar("04-dialogo-crear-servidor");
  await page.getByRole("button", { name: "Crear", exact: true }).click();
  await expect(page.getByRole("heading", { name: servidor, level: 1 })).toBeVisible();

  const canales = page.getByRole("complementary", { name: "Canales" });
  for (const [tipo, nombre] of [["texto", "charla"], ["voz", "sala"]] as const) {
    const canal = `${nombre}-${sufijo()}`;
    await page.getByRole("button", { name: `Crear canal de ${tipo}` }).click();
    await page.getByLabel("Nombre del canal").fill(canal);
    await page.getByRole("button", { name: "Crear", exact: true }).click();
    await expect(canales.getByText(canal)).toBeVisible();
  }
  await capturar("05-servidor-y-canales");

  await page.getByRole("link", { name: "Ajustes" }).click();
  await page.getByRole("button", { name: "Crear invitación" }).click();
  await expect(page.getByLabel("Enlace de invitación")).toBeVisible();
  await capturar("06-ajustes");
});
