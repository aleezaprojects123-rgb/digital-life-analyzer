import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { agentProxyOptions, PREFIX } from "./dev/agentBridge.js";

export default defineConfig(({ command }) => ({
  // The built page is served by the agent from its "ui" folder, at http://127.0.0.1:<port>/, so every file it loads is named
  // relative to the page ("./assets/..."). The dev server keeps the usual "/".
  base: command === "build" ? "./" : "/",
  plugins: [react()],
  build: {
    // No file is turned into a data: address inside the page or its scripts and styles: every picture stays a file in assets/, which the
    // agent's content security policy (img-src 'self') allows and a data: address would not.
    assetsInlineLimit: 0,
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      // In development, calls to /api go to the FastAPI backend, so the browser sees one address.
      "/api": "http://127.0.0.1:8000",
      // DEVELOPMENT ONLY: calls to /agent go to the Digital Life Analyzer agent on this PC, with its access token added
      // by the dev server (see dev/agentBridge.js). The token never reaches the page.
      [PREFIX]: agentProxyOptions(),
    },
  },
  test: {
    environment: "jsdom",
    globals: true,
    setupFiles: "./src/test/setup.js",
  },
}));
