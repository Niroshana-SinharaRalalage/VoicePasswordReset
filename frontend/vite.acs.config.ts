import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  plugins: [react()],
  root: 'acs-calling',
  base: '/acs-calling/',
  build: {
    outDir: '../../src/VoicePasswordReset.Api/wwwroot/acs-calling',
    emptyOutDir: false,
  },
})
