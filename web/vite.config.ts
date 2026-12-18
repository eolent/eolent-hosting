import { execFileSync } from "node:child_process";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";
import type { Plugin } from "vite";

// The id of this build: what the running page compares with the deployed `version.json` to tell a person that a new version is available (the shell's `versionCheck`).
// EOLENT_BUILD_ID if you set one, else the commit (GITHUB_SHA in CI, `git rev-parse HEAD`), else the time of the build; two builds of one commit are the same code and may share an id.
function buildId(): string {
  const set = process.env.EOLENT_BUILD_ID;
  if (set !== undefined && set !== "") {
    return set;
  }
  const sha = process.env.GITHUB_SHA;
  if (sha !== undefined && sha !== "") {
    return sha;
  }
  try {
    return execFileSync("git", ["rev-parse", "HEAD"], { encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
  } catch {
    return new Date().toISOString();
  }
}

const id = buildId();

// Writes version.json, `{ "version": "<id>" }`, beside index.html. The proxy serves it uncached (Caddyfile).
function versionFile(): Plugin {
  return {
    name: "eolent-version-file",
    generateBundle() {
      this.emitFile({ type: "asset", fileName: "version.json", source: JSON.stringify({ version: id }) + "\n" });
    },
  };
}

// The host of the application (src/EolentHosting.Host) listens here by default; the web project reaches it through the proxy, so the browser makes same-origin calls and the host needs no CORS settings.
const api = process.env.EOLENT_API_URL ?? "http://localhost:5000";

export default defineConfig({
  plugins: [react(), tailwindcss(), versionFile()],
  define: { __EOLENT_BUILD_ID__: JSON.stringify(id) },
  server: { port: 5173, proxy: { "/api": api, "/openapi": api } },
  preview: { port: 5173, proxy: { "/api": api, "/openapi": api } },
  test: { environment: "jsdom" },
});
