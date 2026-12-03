import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

// Собранный бандл пишется прямо в wwwroot службы: опубликованное self-contained
// приложение раздаёт интерфейс без какого-либо фронтенд-тулинга во время работы.
export default defineConfig({
  plugins: [vue()],
  build: {
    outDir: '../src/FanControl.Service/wwwroot',
    emptyOutDir: true,
  },
  server: {
    // Явная привязка к IPv4: по умолчанию Vite слушает только ::1, и тогда
    // ни прокси, ни браузер по 127.0.0.1 до сервера не доходят.
    host: '127.0.0.1',
    port: 5173,
    // `npm run dev` проксирует API-вызовы в запущенную службу.
    proxy: { '/api': 'http://127.0.0.1:5080' },
  },
})
