import type { Page } from '@playwright/test';
import { fontsReady } from './boxes';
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

test('at phone width, Settings says how notices reach me and Events what notifies me', async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 812 });
  // Settings › Notifications: only how notices reach me (and the admin's mail server).
  await page.goto('./#/settings/notifications');
  await expect(page.getByRole('heading', { name: 'This device' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Your e-mail address' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Channels for each level' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Quiet hours' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Pause all' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Mail server' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'What to notify' })).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'What notifies me' })).toHaveCount(0);
  await fontsReady(page);
  await expectNoSidewaysScroll(page);

  // The Events page's Notifications tab: the system filters first, each editable in place.
  await page.goto('./#/events/notifications');
  await expect(page.getByRole('heading', { name: 'What notifies me' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Notices sent' })).toBeVisible();
  const system = page.getByRole('list', { name: 'System notices' });
  await expect(system.getByRole('listitem').first()).toContainText('Camera offline');
  await system.getByRole('listitem').first().getByRole('button', { name: 'Notify me' }).click();
  await system.getByRole('listitem').first().getByRole('button', { name: 'Notify me' }).click();
  await expect(system.getByRole('listitem').first()).toContainText('Push, normal');
  await expectNoSidewaysScroll(page);
});

for (const [width, height] of [
  [1280, 900],
  [375, 812],
] as const) {
  test(`at ${String(width)} px, how notices reach me saves itself and keeps to the page`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./#/settings/notifications');
    for (const name of ['Your devices', 'Channels for each level', 'Quiet hours', 'Pause all']) {
      await expect(page.getByRole('heading', { name })).toBeVisible();
    }
    // The mocked box answers in the page: the switch stays off and unmarked once its save took.
    const flip = page.getByRole('switch', { name: 'Normal by e-mail' });
    await flip.click();
    await expect(flip).toHaveAttribute('aria-checked', 'false');
    await page.waitForTimeout(300);
    await expect(flip).not.toHaveAttribute('data-save-failed');
    await expect(flip).toHaveAttribute('aria-checked', 'false');
    await page.getByRole('switch', { name: 'Quiet hours' }).click();
    await expect(page.getByRole('grid', { name: 'Hours of the week' })).toBeVisible();
    await fontsReady(page);
    await expectNoSidewaysScroll(page);
    expect(await page.locator('main').innerText()).not.toContain('·');
  });
}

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
