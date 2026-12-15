import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

// The host of the application (src/EolentHosting.Host) listens here by default; the web project reaches it through the proxy, so the browser makes same-origin calls and the host needs no CORS settings.
const api = process.env.EOLENT_API_URL ?? "http://localhost:5000";

export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: { port: 5173, proxy: { "/api": api, "/openapi": api } },
  preview: { port: 5173, proxy: { "/api": api, "/openapi": api } },
  test: { environment: "jsdom" },
});
