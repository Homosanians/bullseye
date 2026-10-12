import { defineConfig } from '@playwright/test';

// Locally the tests drive the installed Chrome. CI sets PW_BUNDLED_BROWSER=1 and
// installs Playwright's own Chromium instead.
const useBundledBrowser = Boolean(process.env.PW_BUNDLED_BROWSER);
const port = 4173;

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
    command: 'npm run preview',
    url: `http://localhost:${port}/`,
    reuseExistingServer: !process.env.CI,
  },
});
