import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// The built bundle is written straight into the service's wwwroot: the published self-contained
// application serves the UI without any frontend tooling at runtime.
export default defineConfig({
  plugins: [vue()],
  build: {
    outDir: '../src/FanControl.Service/wwwroot',
    emptyOutDir: true,
  },
  server: {
    // Explicit IPv4 binding: by default Vite listens only on ::1, and then
    // neither the proxy nor the browser via 127.0.0.1 reach the server.
    host: '127.0.0.1',
    port: 5173,
    // `npm run dev` proxies API calls to the running service.
    proxy: { '/api': 'http://127.0.0.1:5080' },
  },
})
