import { readFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

const rootDir = dirname(fileURLToPath(import.meta.url))
const settingsPath = resolve(rootDir, '../backend/MusicApp.Api/appsettings.Local.json')
const defaultSettingsPath = resolve(rootDir, '../backend/MusicApp.Api/appsettings.json')

interface AppSettings {
  Server?: { Host?: string; Port?: number }
  Frontend?: { DevPort?: number }
}

let appSettings: AppSettings = {}
for (const path of [settingsPath, defaultSettingsPath]) {
  try {
    appSettings = JSON.parse(readFileSync(path, 'utf8')) as AppSettings
    if (appSettings.Server?.Port) {
      break
    }
  } catch {
    // Try the next config file.
  }
}

const serverHost = appSettings.Server?.Host ?? '0.0.0.0'
const backendHost = ['0.0.0.0', '::', '*', '+'].includes(serverHost) ? '127.0.0.1' : serverHost
const backendPort = appSettings.Server?.Port ?? 5080
const devPort = appSettings.Frontend?.DevPort ?? 5173

export default defineConfig({
  plugins: [react()],
  server: {
    port: devPort,
    proxy: {
      '/api': {
        target: `http://${backendHost}:${backendPort}`,
        changeOrigin: true,
      },
    },
  },
})
