import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'
import { fileURLToPath, URL } from 'node:url'

// The built bundle is written straight into the service's wwwroot, so the published
// self-contained application serves the UI without any frontend tooling at runtime.
export default defineConfig({
  plugins: [vue()],
  resolve: {
    alias: { '@': fileURLToPath(new URL('./src', import.meta.url)) },
  },
  build: {
    outDir: '../src/FanControl.Service/wwwroot',
    emptyOutDir: true,
  },
  server: {
    port: 5173,
    // `npm run dev` proxies API calls to the running service.
    proxy: { '/api': 'http://127.0.0.1:5080' },
  },
})
