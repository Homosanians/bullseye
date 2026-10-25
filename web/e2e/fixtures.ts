import { test as base, expect, type Locator, type Page } from '@playwright/test';

/** How long the close of a test's context is waited for once its steps are done. */
const CLOSE_WAIT_MS = 15_000;

/**
 * Every test also checks the two offline rules: the built app asks for nothing
 * outside its own origin (the API is answered in memory by the mock), and it
 * logs no error.
 */
export const test = base.extend<{ offlineRules: undefined; allowedErrors: RegExp[] }>({
  /** Console errors a test says are its own doing (say why where it is set); none by default. */
  allowedErrors: [[], { option: true }],
  /*
   * On a loaded machine a Chrome now and then stops answering for half a minute, and the close
   * of the context of a test whose steps had all passed took the whole 30 s slot Playwright
   * gives a teardown: 'Tearing down "context" exceeded the test timeout'. The steps decide the
   * test, so the close is waited for a while and then let go: it goes on in the background (a
   * closed context holds nothing a later test uses) and the browser of the worker ends it with
   * the worker. A close that was slow is noted on the test, so it stays visible.
   */
  context: [
    async ({ context }, use, testInfo) => {
      await use(context);
      const closing = context.close({ reason: 'Test ended.' }).then(
        () => true,
        () => true,
      );
      let timer: NodeJS.Timeout | undefined;
      const waited = new Promise<boolean>((resolve) => {
        timer = setTimeout(() => {
          resolve(false);
        }, CLOSE_WAIT_MS);
      });
      const closed = await Promise.race([closing, waited]);
      clearTimeout(timer);
      if (!closed) {
        // Playwright closes the context once more after this; that call must not wait again.
        context.close = () => Promise.resolve();
        testInfo.annotations.push({
          type: 'slow context close',
          description: `The browser did not close the context in ${String(CLOSE_WAIT_MS / 1000)} s; let go.`,
        });
      }
    },
    { scope: 'test', box: true },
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
