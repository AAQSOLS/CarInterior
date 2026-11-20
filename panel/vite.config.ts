import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// The API serves the built files at /panel/ (one deployable, BACKEND-SPEC.md §1).
export default defineConfig({
  base: "/panel/",
  plugins: [react()],
  build: {
    outDir: "../src/CarInterior.Api/wwwroot/panel",
    emptyOutDir: true,
    // The API sends a strict CSP (script-src 'self'): keep every script in a file, nothing inline.
    modulePreload: { polyfill: false },
    assetsInlineLimit: 0,
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: { "/api": "http://127.0.0.1:5077" },
  },
});
