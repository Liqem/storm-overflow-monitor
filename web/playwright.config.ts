import { defineConfig, devices } from '@playwright/test';

const url = 'http://localhost:4173/storm-overflow-monitor/';

export default defineConfig({
  testDir: './e2e',
  testMatch: '*.spec.ts',
  forbidOnly: !!process.env['CI'],
  retries: process.env['CI'] ? 1 : 0,
  use: { baseURL: url, trace: 'retain-on-failure' },
  projects: [
    { name: 'desktop', use: { ...devices['Desktop Chrome'] } },
    { name: 'mobile', use: { ...devices['Pixel 7'] } },
  ],
  webServer: { command: 'node e2e/serve.mjs', url, reuseExistingServer: !process.env['CI'] },
});
