import react from "@vitejs/plugin-react";
import { loadEnv } from "vite";
import { defineConfig } from "vitest/config";

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), "VITE_");
  const target = env.VITE_API_TARGET || "http://localhost:8080";

  return {
    plugins: [react()],
    server: {
      // Mismo origen en desarrollo: la API no necesita CORS.
      proxy: {
        "/api": { target },
        "/health": { target },
        // SignalR: negociación por HTTP y después WebSocket.
        "/hubs": { target, ws: true },
      },
    },
    test: {
      environment: "jsdom",
      include: ["src/**/*.test.{ts,tsx}"],
      restoreMocks: true,
    },
  };
});
