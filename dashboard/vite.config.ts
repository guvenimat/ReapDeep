import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  build: {
    rollupOptions: {
      input: { main: 'index.html', replay: 'replay.html' },
    },
  },
  server: {
    port: 3000,
    proxy: {
      '/api': 'http://localhost:8001',
      '/healthz': 'http://localhost:8001',
    },
  },
})
