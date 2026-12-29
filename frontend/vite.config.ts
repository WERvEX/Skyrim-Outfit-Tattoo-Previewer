import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://127.0.0.1:5177',
        changeOrigin: true,
      },
    },
  },
  build: {
    outDir: '../backend/SkyrimPreview.Server/wwwroot',
    emptyOutDir: true,
    chunkSizeWarningLimit: 1000,
  },
})
