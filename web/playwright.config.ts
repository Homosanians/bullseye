import { defineConfig } from '@playwright/test';

// Locally the tests drive the installed Chrome. CI sets PW_BUNDLED_BROWSER=1 and
// installs Playwright's own Chromium instead.
const useBundledBrowser = Boolean(process.env.PW_BUNDLED_BROWSER);
// PW_PORT gives a run its own port, where another run's server may hold 4173.
const port = Number(process.env.PW_PORT ?? 4173);

export default defineConfig({
  testDir: 'e2e',
  fullyParallel: true,
  forbidOnly: Boolean(process.env.CI),
  // A test that passes only on a second try is a failing test.
  retries: 0,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: `http://localhost:${port}/`,
    browserName: 'chromium',
    channel: useBundledBrowser ? undefined : 'chrome',
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
  },
  // Serves the output of `npm run e2e:build`: the real bundle with the mocked API.
  webServer: {
    command: `npx vite preview --port ${port} --strictPort`,
    url: `http://localhost:${port}/`,
    reuseExistingServer: !process.env.CI,
  },
});
