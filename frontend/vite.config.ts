import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  base: '/voice-assistant/',
  build: {
    outDir: '../src/VoicePasswordReset.Api/wwwroot/voice-assistant',
    emptyOutDir: false,
  },
})
