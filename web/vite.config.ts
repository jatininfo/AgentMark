import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

function resolveBuildNumber(): string {
  const fromEnv = process.env.BUILD_NUMBER?.trim()
  if (fromEnv) return fromEnv
  const filePath = resolve(__dirname, '../BUILD_NUMBER')
  if (existsSync(filePath)) {
    const raw = readFileSync(filePath, 'utf-8').trim()
    if (raw) return raw
  }
  return '1'
}

const buildNumber = resolveBuildNumber()
const appVersion = `1.0.${buildNumber}`
const buildTimeUtc = new Date().toISOString()

const backendTarget = process.env.VITE_API_TARGET || 'http://127.0.0.1:8081'

export default defineConfig({
  plugins: [react()],
  define: {
    __APP_VERSION__: JSON.stringify(appVersion),
    __BUILD_NUMBER__: JSON.stringify(buildNumber),
    __BUILD_TIME_UTC__: JSON.stringify(buildTimeUtc),
  },
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: backendTarget,
        changeOrigin: true,
      },
      '/health': {
        target: backendTarget,
        changeOrigin: true,
      },
      '/status': {
        target: backendTarget,
        changeOrigin: true,
      },
      '/hubs': {
        target: backendTarget,
        changeOrigin: true,
        ws: true,
      },
    },
  },
})
