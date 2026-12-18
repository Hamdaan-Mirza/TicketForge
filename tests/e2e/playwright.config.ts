import { defineConfig, devices } from '@playwright/test';
import os from 'node:os';
import path from 'node:path';

// One fresh SQLite database per run. Workers inherit process.env, so they all agree on the same value.
process.env.E2E_DB ??= path.join(os.tmpdir(), `ticketforge-e2e-${Date.now()}.db`);
const port = Number(process.env.E2E_PORT ?? 5299);
// Set E2E_BASE_URL to test an app that is already running (e.g. the Docker container) instead of starting one.
const externalBaseURL = process.env.E2E_BASE_URL;
export const baseURL = externalBaseURL ?? `http://127.0.0.1:${port}`;

export default defineConfig({
  testDir: './specs',
  // The specs share one seeded database and buy real seats, so run them one at a time.
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  timeout: 60_000,
  use: {
    baseURL,
    trace: 'retain-on-failure',
    ...devices['Desktop Chrome'],
  },
  webServer: externalBaseURL ? undefined : {
    command: 'dotnet run --project ../../src/TicketForge.Web --no-launch-profile',
    url: `${baseURL}/health`,
    timeout: 180_000,
    reuseExistingServer: false,
    stdout: 'ignore',
    stderr: 'pipe',
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: baseURL,
      ConnectionStrings__DefaultConnection: `Data Source=${process.env.E2E_DB}`,
      RateLimiting__AuthPermitLimit: '1000',
    },
  },
});
