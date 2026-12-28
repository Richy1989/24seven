import { mkdtempSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { defineConfig } from '@playwright/test'

// End to end: the built SPA served by a real server on an empty SQLite database.
// Needs `npm run build` and `dotnet build -c Release` first; then `npm run test:e2e`.
const port = Number(process.env.E2E_PORT ?? 5388)
const server = resolve(import.meta.dirname, '../core/calendarITCore/calendarITCore/bin/Release/net10.0')

export default defineConfig({
  testDir: 'e2e',
  fullyParallel: false,
  workers: 1, // one server, one account
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: `http://127.0.0.1:${port}`,
    timezoneId: 'Europe/Vienna',
    locale: 'en-GB',
    trace: 'retain-on-failure',
    // A Chromium that is already installed, instead of `npx playwright install chromium`.
    launchOptions: { executablePath: process.env.E2E_CHROMIUM || undefined },
  },
  webServer: {
    command: 'dotnet calendarITCore.dll',
    cwd: server,
    url: `http://127.0.0.1:${port}/ready`,
    env: {
      ASPNETCORE_URLS: `http://127.0.0.1:${port}`,
      ASPNETCORE_WEBROOT: resolve(import.meta.dirname, 'dist'),
      APPDATA_PATH: mkdtempSync(join(tmpdir(), '24seven-e2e-')),
      JWT_SIGNING_KEY: 'end-to-end-tests-0123456789-0123456789',
      AUTH_RATE_LIMIT_PER_MINUTE: '200', // every test signs in, all from one address
    },
  },
})
