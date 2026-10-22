import { defineConfig } from '@playwright/test';

// The browser test against a running box (`bash deploy/e2e.sh <image> --browser`). Not the
// mocked e2e: this one needs the box, CameraSim and a browser that decodes H.264, which is the
// installed Chrome (PW_BUNDLED_BROWSER=1 takes Playwright's own Chromium instead).
const pin = process.env.BULLSEYE_E2E_CERT_SPKI;

export default defineConfig({
  testDir: 'e2e-full',
  // BULLSEYE_E2E_GREP runs the tests whose title matches (one file's worth against a running box).
  grep: process.env.BULLSEYE_E2E_GREP ? new RegExp(process.env.BULLSEYE_E2E_GREP) : undefined,
  fullyParallel: false,
  workers: 1,
  forbidOnly: Boolean(process.env.CI),
  // A test that passes only on a second try is a failing test.
  retries: 0,
  timeout: 240_000,
  reporter: [['list'], ['html', { open: 'never', outputFolder: 'playwright-report-full' }]],
  use: {
    baseURL: process.env.BULLSEYE_E2E_URL ?? 'https://localhost:28443/',
    browserName: 'chromium',
    channel: process.env.PW_BUNDLED_BROWSER ? undefined : 'chrome',
    // The box's certificate is its own. With its public key's hash (deploy/e2e.sh reads it from
    // the box) the browser trusts that certificate and no other; without it, any.
    ignoreHTTPSErrors: !pin,
    launchOptions: pin ? { args: [`--ignore-certificate-errors-spki-list=${pin}`] } : {},
    viewport: { width: 1440, height: 900 },
    trace: 'retain-on-failure',
    video: 'retain-on-failure',
  },
});
