import { defineConfig, loadEnv } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig(({ mode }) => {
  // Load environment variables from .env files
  const env = loadEnv(mode, process.cwd(), '')
  
  // Use the loaded variable or fallback to a default
  const apiTarget = env.VITE_API_URL || 'https://localhost:64425/'

  return {
    plugins: [react()],
    server: {
      proxy: {
        '/api': {
          target: apiTarget,
          changeOrigin: true,
          secure: false, // often needed for local HTTPS self-signed certs
        }
      }
    }
  }
})