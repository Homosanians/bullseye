import type { Page } from '@playwright/test';
import { fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';

/** The settings content scrolls inside `main`: neither it nor the page may scroll sideways. */
async function expectNoSidewaysScroll(page: Page) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => {
    const main = document.querySelector('main');
    return { scrollWidth: main?.scrollWidth ?? 0, clientWidth: main?.clientWidth ?? 0 };
  });
  expect(scrollWidth, 'main scrolls sideways').toBeLessThanOrEqual(clientWidth);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    page.viewportSize()?.width ?? 0,
  );
}

test('notifications page at phone width', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/settings/notifications');

  await expect(page.getByRole('heading', { name: 'What to notify' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'This device' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Mail server' })).toBeVisible();
  await fontsReady(page);
  await expectNoSidewaysScroll(page);

  // Every toggle and every text action is a finger high.
  const targets = page.locator(
    'main button[aria-pressed], main button:has-text("Remove"), main button:has-text("Turn on push")',
  );
  const count = await targets.count();
  expect(count).toBeGreaterThan(8);
  for (let at = 0; at < count; at++) {
    const box = await targets.nth(at).boundingBox();
    expect(box?.height ?? 0, `target ${at.toString()} is 44 px high`).toBeGreaterThanOrEqual(43.5);
    expect(box?.width ?? 0, `target ${at.toString()} is 44 px wide`).toBeGreaterThanOrEqual(43.5);
  }
  // Each row's toggles stay inside the screen at the right.
  const last = await page.getByRole('button', { name: 'E-mail for Camera offline' }).boundingBox();
  expect((last?.x ?? 0) + (last?.width ?? 0)).toBeLessThanOrEqual(375);
});

test('a change of the camera filter enables Save, and saving keeps the rule rows their size', async ({
  page,
}) => {
  await page.goto('./#/settings/notifications');
  const row = page.getByRole('listitem').filter({ hasText: 'Camera offline' }).first();
  await expect(row).toBeVisible();
  await fontsReady(page);
  const before = await settledBox(row);
  const save = page.getByRole('button', { name: 'Save' }).first();

  // The mock box has no push device, so the bell is greyed until one is added; the filter is not.
  await expect(page.getByRole('button', { name: 'Push for Camera offline' })).toBeDisabled();
  await page.getByRole('radio', { name: 'Only' }).first().check({ force: true });
  await expect(save).toBeEnabled();
  await save.click();

  await expect(page.getByRole('button', { name: 'Saved' })).toBeVisible();
  // The row keeps its size (scrolling to the button may move it, so only its size is compared).
  const after = await row.boundingBox();
  expect([after?.width, after?.height]).toEqual([before.width, before.height]);
});

test('a row that cannot notify says why, and its link opens the type in Recording', async ({
  page,
}) => {
  await page.goto('./#/settings/notifications');
  // Input signal starts not detected; motion is detected but not an Alert.
  const input = page.getByRole('listitem').filter({ hasText: 'Input signal' });
  await expect(input).toContainText('Not detected: turn on in Recording › Event types');
  await expect(page.getByRole('listitem').filter({ hasText: 'Motion' }).first()).toContainText(
    'Not an alert: turn on Alert in Recording › Event types',
  );
  await expect(
    page.getByRole('button', { name: 'Push for Input signal' }),
  ).toHaveAccessibleDescription('Not detected: turn on in Recording › Event types');

  await input.getByRole('link', { name: 'Recording › Event types' }).click();
  await expect(page).toHaveURL(/#\/settings\/recording$/);
  await expect(page.getByRole('checkbox', { name: 'Detect Input signal' })).toBeFocused();
});

test('the manifest and the service worker are served by the app', async ({ page }) => {
  await page.goto('./#/live');
  const manifest = await page.evaluate(async () => {
    const link = document.querySelector<HTMLLinkElement>('link[rel="manifest"]');
    const answer = await fetch(link?.href ?? '');
    return { ok: answer.ok, body: (await answer.json()) as { display: string; icons: unknown[] } };
  });
  expect(manifest.ok).toBe(true);
  expect(manifest.body.display).toBe('standalone');
  expect(manifest.body.icons).toHaveLength(3);
  const worker = await page.request.get('./sw.js');
  expect(worker.ok()).toBe(true);
});
