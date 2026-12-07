import { defineConfig, devices } from "@playwright/test";

// Las pruebas E2E usan la API real (docker compose): ver README, sección «Cliente web».
export default defineConfig({
  testDir: "./e2e",
  globalSetup: "./e2e/global-setup.ts",
  // Un solo worker: las pruebas comparten la base de datos y los usuarios se crean por la API.
  workers: 1,
  fullyParallel: false,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 30_000,
  expect: { timeout: 10_000 },
  reporter: [["list"], ["html", { open: "never" }]],
  use: {
    baseURL: "http://localhost:5173",
    // Las trazas guardan contraseñas de prueba y cabeceras Bearer: desactivadas salvo que se pidan
    // (E2E_TRACE=1 o --trace). No las adjuntes a issues ni a artefactos públicos.
    trace: process.env.E2E_TRACE ? "retain-on-failure" : "off",
    screenshot: "only-on-failure",
  },
  projects: [
    {
      name: "chromium",
      use: {
        ...devices["Desktop Chrome"],
        // Voz: Chromium acepta solo el permiso del micrófono y usa un micrófono falso (un tono), sin hardware ni diálogos.
        permissions: ["microphone"],
        launchOptions: { args: ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream"] },
      },
    },
  ],
  webServer: {
    command: "npm run dev",
    url: "http://localhost:5173",
    reuseExistingServer: !process.env.CI,
  },
});
