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

test('at phone width, Preferences says how notices reach me and Events what notifies me', async ({
  page,
}) => {
  // A browser that was not asked yet. Playwright's own headless Chromium says "denied" to every page,
  // whatever permission the test grants it.
  await page.addInitScript(() => {
    Object.defineProperty(Notification, 'permission', { get: () => 'default' });
  });
  await page.setViewportSize({ width: 375, height: 812 });
  // The admin's mail server is the server's: Settings › Notifications.
  await page.goto('./#/settings/notifications');
  await expect(page.getByRole('heading', { name: 'Mail server' })).toBeVisible();
  // Preferences: only how notices reach me, for my account and on this device.
  await page.goto('./#/preferences');
  const account = page.getByRole('region', { name: 'Account' });
  await expect(account.getByRole('button', { name: /^Channels / })).toBeVisible();
  await expect(account.getByRole('textbox', { name: 'E-mail address' })).toBeVisible();
  await expect(account.getByRole('switch', { name: 'Quiet hours' })).toBeVisible();
  await expect(account.getByRole('button', { name: /^Pause until / })).toBeVisible();
  await expect(account.getByRole('button', { name: /^Your devices / })).toBeVisible();
  await expect(
    page
      .getByRole('region', { name: 'This device' })
      .getByRole('button', { name: 'Turn on push on this device' }),
  ).toBeVisible();
  await expect(page.getByRole('heading', { name: 'What to notify' })).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'What notifies me' })).toHaveCount(0);
  await fontsReady(page);
  await expectNoSidewaysScroll(page);

  // The Events page's Notifications tab: the box's own notices first, a switch on each row.
  await page.goto('./#/events/notifications');
  await expect(page.getByRole('heading', { name: 'Notifications', exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Notifications sent' })).toBeVisible();
  const box = page.getByRole('list', { name: 'Bullseye' });
  await expect(box.getByRole('listitem').first()).toContainText('Camera offline');
  await box.getByRole('switch', { name: 'Camera offline' }).click();
  await expect(box.getByRole('switch', { name: 'Camera offline' })).toHaveAttribute(
    'aria-checked',
    'true',
  );
  await expect(box.getByRole('listitem').first()).toContainText('Normal');
  await expectNoSidewaysScroll(page);
});

/** Where the brief's screenshots go, when a run asks for them (NOTIF_SHOTS_DIR). */
const SHOTS = process.env.NOTIF_SHOTS_DIR;

for (const [width, height] of [
  [1280, 900],
  [375, 812],
] as const) {
  test(`at ${String(width)} px, the Notifications tab groups, names plainly and opens a row's panel`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.emulateMedia({ colorScheme: 'dark' });
    await page.goto('./#/events/notifications');
    const box = page.getByRole('list', { name: 'Bullseye' });
    await expect(box.getByRole('listitem').first()).toContainText('Camera offline');
    await expect(box.locator('[data-icon-tile]').first()).toBeVisible();
    const system = page.getByRole('list', { name: 'System' });
    await expect(system.getByRole('switch')).toHaveCount(2);
    await expect(system.locator('[data-icon-tile]')).toHaveCount(0);
    await expect(page.getByRole('radiogroup', { name: 'Group by' })).toBeVisible();
    const words = (await page.locator('main').textContent()) ?? '';
    expect(words).not.toMatch(/system:|onvif_profile|server_analytics|[·›]|Loading/);
    // A switch subscribes: Camera offline and Gate on, the rest stays quieter.
    const shared = page.getByRole('list', { name: 'Shared' });
    for (const on of [
      box.getByRole('switch', { name: 'Camera offline' }),
      box.getByRole('switch', { name: 'Storage problem' }),
      shared.getByRole('switch', { name: 'Gate' }),
    ]) {
      await on.click();
      await expect(on).toHaveAttribute('aria-checked', 'true');
    }
    await expect(box.getByRole('listitem').first()).toContainText('Normal');
    // Each row keeps to its 52 px at least, and nothing runs off the page.
    const row = await box.getByRole('listitem').first().boundingBox();
    expect(row?.height ?? 0).toBeGreaterThanOrEqual(52);
    await fontsReady(page);
    await expectNoSidewaysScroll(page);
    await page
      .getByRole('heading', { name: 'Notifications', exact: true })
      .scrollIntoViewIfNeeded();
    if (SHOTS !== undefined)
      await page.screenshot({ path: `${SHOTS}/list-${String(width)}-dark.png` });

    // A press on a row opens its panel.
    await shared.getByRole('button', { name: /^Gate/ }).click();
    const panel =
      width < 768
        ? page.getByRole('dialog', { name: 'Gate' })
        : page.getByRole('complementary', { name: 'Gate' });
    await expect(panel).toBeVisible();
    await expect(panel.getByRole('button', { name: 'Send a test' })).toBeVisible();
    await expect(panel.getByRole('button', { name: 'Pause 1 h' })).toBeVisible();
    await expect(panel.getByRole('link', { name: 'Edit the filter' })).toBeVisible();
    await expect(panel).not.toContainText('›');
    await expect(panel.getByText('Nothing sent yet')).toBeVisible();
    await expect(panel.getByRole('button', { name: 'Urgency: Normal' })).toBeVisible();
    await expect(panel.getByRole('button', { name: /^Channels: As in Settings/ })).toBeVisible();
    // The break says its value, never a cut placeholder.
    await expect(panel.getByRole('button', { name: /^At most once every: 1 min/ })).toBeVisible();
    await expect(panel.getByRole('button', { name: 'Save' })).toHaveCount(0);
    // The two actions are equal, side by side.
    const [test, pause] = await Promise.all([
      panel.getByRole('button', { name: 'Send a test' }).boundingBox(),
      panel.getByRole('button', { name: 'Pause 1 h' }).boundingBox(),
    ]);
    expect(Math.round(test?.width ?? 0)).toBe(Math.round(pause?.width ?? 1));
    expect(Math.round(test?.y ?? 0)).toBe(Math.round(pause?.y ?? 1));
    // The break's field shows its value, never a cut "The came…".
    await panel.getByRole('button', { name: /^At most once every: / }).click();
    await expect(panel.getByRole('spinbutton', { name: 'At most once every' })).toHaveValue('1');
    await panel.getByRole('button', { name: /^At most once every: / }).click();
    // A press on Urgency edits it in place.
    await panel.getByRole('button', { name: 'Urgency: Normal' }).click();
    await expect(panel.getByRole('radiogroup', { name: 'Urgency' })).toBeVisible();
    const shown = await panel.boundingBox();
    expect((shown?.x ?? 0) + (shown?.width ?? 0)).toBeLessThanOrEqual(width + 1);
    if (SHOTS !== undefined)
      await page.screenshot({ path: `${SHOTS}/panel-${String(width)}-dark.png` });
    await panel.getByRole('button', { name: 'Send a test' }).click();
    await expect(panel.getByRole('button', { name: /Sent/ })).toBeVisible();
  });
}

for (const [width, height] of [
  [1280, 900],
  [375, 812],
] as const) {
  test(`at ${String(width)} px, how notices reach me saves itself and keeps to the page`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./#/preferences');
    // On a phone the channels are a row that opens them in a sheet.
    const sheet = page.getByRole('dialog', { name: 'Channels' });
    if (width < 600) {
      await page.getByRole('button', { name: /^Channels / }).click();
      await expect(sheet).toBeVisible();
    } else {
      await expect(page.getByRole('heading', { name: 'Your devices' })).toBeVisible();
    }
    // The mocked box answers in the page: the switch stays off and unmarked once its save took.
    const flip = page.getByRole('switch', { name: 'Normal by e-mail' });
    await flip.click();
    await expect(flip).not.toBeChecked();
    await page.waitForTimeout(300);
    await expect(flip).not.toHaveAttribute('data-save-failed');
    await expect(flip).not.toBeChecked();
    if (width < 600) {
      await page.keyboard.press('Escape');
      await expect(sheet).toHaveCount(0);
    }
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

for (const width of [768, 1024]) {
  test(`at ${String(width)} px a row's panel opens over the page, which keeps its list and does not scroll sideways`, async ({
    page,
  }) => {
    // Docked below 1230 px, the panel squeezed the list to 286 px at 768 and lay over a row's
    // switch (2026-11-15). Below 1230 px it is modal (`usePanelDocks`).
    await page.setViewportSize({ width, height: 900 });
    await page.goto('./#/events/notifications');
    const list = page.locator('section[aria-labelledby="notifications-title"]');
    const gate = page.getByRole('list', { name: 'Shared' }).getByRole('button', { name: /^Gate/ });
    await expect(gate).toBeVisible();
    const before = await list.boundingBox();
    await gate.click();

    await expect(page.getByRole('dialog', { name: 'Gate' })).toBeVisible();
    await expect(page.getByRole('complementary', { name: 'Gate' })).toHaveCount(0);
    const after = await list.boundingBox();
    expect(after?.width).toBe(before?.width);
    await expectNoSidewaysScroll(page);
  });
}
