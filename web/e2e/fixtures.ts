import { test as base, expect, type Locator, type Page } from '@playwright/test';

/**
 * Every test also checks the two offline rules: the built app asks for nothing
 * outside its own origin (the API is answered in memory by the mock), and it
 * logs no error.
 */
export const test = base.extend<{ offlineRules: undefined; allowedErrors: RegExp[] }>({
  /** Console errors a test says are its own doing (say why where it is set); none by default. */
  allowedErrors: [[], { option: true }],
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
