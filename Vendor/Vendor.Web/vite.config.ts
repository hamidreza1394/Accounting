import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import { fileURLToPath } from 'node:url';
import { readFileSync } from 'node:fs';

const packageVersion = (JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')) as { version: string }).version;
const vendorServerUrl = process.env.FARANO_VENDOR_SERVER_URL ?? 'https://localhost:5001';

export default defineConfig({
  base: '/',
  define: { __FARANOU_VENDOR_VERSION__: JSON.stringify(packageVersion) },
  plugins: [react(), tailwindcss()],
  resolve: { alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) } },
  build: { outDir: '../Vendor.Host/wwwroot', emptyOutDir: true, sourcemap: false },
  server: {
    port: 5174, strictPort: true,
    // Arena's HTTPS preview proxy uses a generated hostname. Opt in only for that temporary
    // verification server; normal/local development keeps Vite's host allowlist unchanged.
    ...(process.env.FARANO_VENDOR_PREVIEW_ALLOWED_HOSTS === '1' ? { allowedHosts: true } : {}),
    proxy: { '/api': { target: vendorServerUrl, changeOrigin: false, secure: false }, '/health': { target: vendorServerUrl, changeOrigin: false, secure: false } },
  },
  test: { environment: 'jsdom', globals: true, setupFiles: ['./src/test/setup.ts'], css: false, testTimeout: 20000, hookTimeout: 20000 },
});
