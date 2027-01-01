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
  // How long a test may take, and how long one look at the page waits: each finds a page that hangs, and says nothing of
  // speed. The pull requests' runner takes more than twice as long as main's.
  timeout: 90_000,
  expect: { timeout: 20_000 },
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
  projects: [
    // The desktop specs, as they always were.
    {
      name: 'desktop',
      testIgnore: [
        '**/mobile.spec.ts',
        '**/phoneLayout.spec.ts',
        '**/tablet.spec.ts',
        '**/scrollerTouch.spec.ts',
        '**/gridZoomTouch.spec.ts',
        '**/logsPhone.spec.ts',
        '**/devicesAlertsPhone.spec.ts',
        '**/devicesTableTouch.spec.ts',
        '**/gridTimelinePhone.spec.ts',
        '**/offlineBandsPhone.spec.ts',
        '**/intelligencePhone.spec.ts',
        '**/zonesPhone.spec.ts',
        '**/zonesFullPicturePhone.spec.ts',
        '**/eventTypesPhone.spec.ts',
        '**/choiceRowPhone.spec.ts',
        '**/pwaZoom.spec.ts',
        '**/touchTargets.spec.ts',
      ],
    },
    // A phone: 390 x 844, a touch screen and a phone's user agent, over the screens of the app.
    {
      name: 'mobile',
      testMatch: [
        '**/mobile.spec.ts',
        '**/phoneLayout.spec.ts',
        '**/cases.spec.ts',
        '**/apiTokens.spec.ts',
        '**/timelineRange.spec.ts',
        '**/gridZoomTouch.spec.ts',
        '**/logsPhone.spec.ts',
        '**/devicesAlertsPhone.spec.ts',
        '**/ptzButtons.spec.ts',
        '**/gridTimelinePhone.spec.ts',
        '**/offlineBandsPhone.spec.ts',
        '**/intelligencePhone.spec.ts',
        '**/zonesPhone.spec.ts',
        '**/zonesFullPicturePhone.spec.ts',
        '**/eventTypesPhone.spec.ts',
        '**/choiceRowPhone.spec.ts',
        '**/pwaZoom.spec.ts',
        '**/touchTargets.spec.ts',
      ],
      use: {
        viewport: { width: 390, height: 844 },
        hasTouch: true,
        isMobile: true,
        deviceScaleFactor: 2,
        userAgent:
          'Mozilla/5.0 (Linux; Android 14; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36',
      },
    },
    // A tablet held upright: the same screens, still no sideways scroll.
    {
      name: 'tablet',
      testMatch: [
        '**/tablet.spec.ts',
        '**/scrollerTouch.spec.ts',
        '**/gridZoomTouch.spec.ts',
        '**/devicesTableTouch.spec.ts',
        '**/touchTargets.spec.ts',
      ],
      use: { viewport: { width: 768, height: 1024 }, hasTouch: true, isMobile: true },
    },
  ],
  // Serves the output of `npm run e2e:build`: the real bundle with the mocked API.
  webServer: {
    command: `npx vite preview --port ${port} --strictPort`,
    url: `http://localhost:${port}/`,
    // A run with its own PW_PORT starts its own server: a server already on that port is another
    // run's, maybe of an old build, and is refused (the port is taken) rather than tested.
    reuseExistingServer: !process.env.CI && process.env.PW_PORT === undefined,
  },
});
