import { test as base, expect, type Locator, type Page } from '@playwright/test';

/** The time the close of a test's context gets, in a slot of its own apart from the test's. */
const CLOSE_TIMEOUT_MS = 90_000;
/** A close that takes longer than this is noted on the test. */
const SLOW_CLOSE_MS = 15_000;

/**
 * Every test also checks the two offline rules: the built app asks for nothing
 * outside its own origin (the API is answered in memory by the mock), and it
 * logs no error.
 */
export const test = base.extend<{
  offlineRules: undefined;
  allowedErrors: RegExp[];
  feedChoice: string | null;
  feedChoiceSet: undefined;
}>({
  /** Console errors a test says are its own doing (say why where it is set); none by default. */
  allowedErrors: [[], { option: true }],
  /*
   * What the Feed's picker starts on for a user with no choice of their own. The
   * timeline specs were written for one camera's scale marking every event, so they start on All
   * events; the feed's own specs set null to see the app's default, Alerts.
   */
  feedChoice: ['all', { option: true }],
  feedChoiceSet: [
    async ({ page, feedChoice }, use) => {
      if (feedChoice !== null) {
        await page.addInitScript((choice) => {
          const proto = Storage.prototype;
          const read = Object.getOwnPropertyDescriptor(proto, 'getItem')?.value as (
            this: Storage,
            key: string,
          ) => string | null;
          proto.getItem = function (this: Storage, key: string) {
            const held = read.call(this, key);
            return held === null && key.startsWith('bullseye.feedChoice.') ? choice : held;
          };
        }, feedChoice);
      }
      await use(undefined);
    },
    { auto: true },
  ],
  /*
   * On a loaded machine a Chrome now and then stops answering for half a minute, and the close
   * of the context of a test whose steps had all passed took the whole 30 s slot Playwright
   * gives a teardown: 'Tearing down "context" exceeded the test timeout'. So the close is
   * waited for to the end, in a slot of its own (the timeout of this fixture), and a slow one is
   * noted on the test, so it stays visible.
   *
   * The close is never let go half done. A context still closing stays on the worker's list of
   * contexts while its request context is already disposed, and the next test of the worker
   * starts by opening a trace chunk on every listed context, that request context included: the
   * next test then fails before its first step with 'apiRequestContext._wrapApiCall: Target
   * page, context or browser has been closed'.
   */
  context: [
    async ({ context }, use, testInfo) => {
      await use(context);
      const started = performance.now();
      const reason =
        testInfo.status === 'timedOut'
          ? `Test timeout of ${String(testInfo.timeout)}ms exceeded.`
          : 'Test ended.';
      await context.close({ reason });
      const took = performance.now() - started;
      if (took > SLOW_CLOSE_MS) {
        testInfo.annotations.push({
          type: 'slow context close',
          description: `The browser took ${(took / 1000).toFixed(1)} s to close the context.`,
        });
      }
    },
    { scope: 'test', box: true, timeout: CLOSE_TIMEOUT_MS },
  ],
  offlineRules: [
    async ({ page, baseURL, allowedErrors }, use) => {
      const origin = new URL(baseURL ?? '').origin;
      const foreign: string[] = [];
      const errors: string[] = [];
      page.on('request', (request) => {
        const url = new URL(request.url());
        if (url.protocol !== 'data:' && url.protocol !== 'blob:' && url.origin !== origin) {
          foreign.push(request.url());
        }
      });
      const own = (text: string) => !allowedErrors.some((pattern) => pattern.test(text));
      page.on('console', (message) => {
        if (message.type() === 'error' && own(message.text())) errors.push(message.text());
      });
      page.on('pageerror', (error) => {
        if (own(error.message)) errors.push(error.message);
      });

      await use(undefined);

      expect(foreign, 'requests to another origin').toEqual([]);
      expect(errors, 'errors in the browser console').toEqual([]);
    },
    { auto: true },
  ],
});

export { expect };

/** Opens the Devices screen and waits for the table. `search` is a query for the demo box (`?retention=days`). */
export async function openDevices(page: Page, search = ''): Promise<Locator> {
  await page.goto(`./${search}#/devices`);
  const table = page.getByRole('table', { name: 'Devices' });
  await expect(table).toBeVisible();
  return table;
}

/** The text of one column, top to bottom. Column 0 is the status dot, 1 the type. */
export async function columnTexts(table: Locator, column: number): Promise<string[]> {
  return table.locator(`tbody tr td:nth-child(${column + 1})`).allInnerTexts();
}
