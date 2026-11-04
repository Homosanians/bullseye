import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { openMoreControls } from './layout';

/*
 * The stats overlay (Task 88) in a real browser on the mocked box: Shift+D and the Stats button turn it on and
 * off, it floats over the picture without taking the controls' presses, the choice is kept for the browser,
 * Copy gives text, and on a phone it is a sheet. Nothing scrolls sideways at 375 px.
 */

const sideways = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

async function openGate(page: Page, hash = '#/live/gate') {
  await page.goto(`./${hash}`);
  await expect(page.getByRole('slider', { name: 'Time on the scale' })).toBeVisible();
}

test.describe('on a desktop', () => {
  test('Shift+D opens the panel over the picture and closes it, and the choice is kept', async ({
    page,
  }) => {
    await openGate(page);
    const panel = page.getByTestId('stats-overlay');
    await expect(panel).toBeHidden();

    await page.keyboard.press('Shift+D');
    await expect(panel).toBeVisible();
    await expect(panel.getByText('Received fps')).toBeVisible();
    await expect(panel.getByText('Send queue')).toBeVisible();
    await expect(panel.getByText('CPU recorder')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Debug' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );

    // It floats over the picture's top-left and lets presses through to what is under it.
    expect(await panel.evaluate((element) => getComputedStyle(element).pointerEvents)).toBe('none');
    const tile = await page.getByRole('figure').first().boundingBox();
    const box = await panel.boundingBox();
    expect(tile).not.toBeNull();
    expect(box).not.toBeNull();
    expect(box?.x ?? 0).toBeLessThan((tile?.x ?? 0) + 40);
    expect(box?.y ?? 0).toBeLessThan((tile?.y ?? 0) + 120);

    // Kept for this browser: after a reload it is open.
    await page.reload();
    await expect(page.getByTestId('stats-overlay')).toBeVisible();

    await page.getByTestId('stats-overlay').getByRole('button', { name: 'Close' }).click();
    await expect(page.getByTestId('stats-overlay')).toBeHidden();
    await page.reload();
    await expect(page.getByRole('slider', { name: 'Time on the scale' })).toBeVisible();
    await expect(page.getByTestId('stats-overlay')).toBeHidden();
  });

  test('the Stats button of the bar turns it on, in live and in playback', async ({ page }) => {
    await openGate(page);
    await page.getByRole('button', { name: 'Debug' }).click();
    await expect(page.getByTestId('stats-overlay')).toBeVisible();
    await page.getByRole('button', { name: 'Debug' }).click();
    await expect(page.getByTestId('stats-overlay')).toBeHidden();

    await openGate(page, `#/live/gate?at=${Date.now() - 3 * 3_600_000}`);
    await page.keyboard.press('Shift+D');
    const panel = page.getByTestId('stats-overlay');
    await expect(panel).toBeVisible();
    await expect(panel.getByText('Segment')).toBeVisible();
    await expect(panel.getByText('Behind live')).toHaveCount(0);
  });

  test('Copy puts the values on the clipboard as text', async ({ page, context }) => {
    await context.grantPermissions(['clipboard-read', 'clipboard-write']);
    await openGate(page);
    await page.keyboard.press('Shift+D');
    const panel = page.getByTestId('stats-overlay');
    await expect(panel.getByText('Received fps')).toBeVisible();
    const copy = panel.getByRole('button', { name: 'Copy' });
    await copy.click();
    // The button itself says it, with a check, for a moment (CopyFace).
    await expect(copy.locator('svg')).toBeVisible();
    const text = await page.evaluate(() => navigator.clipboard.readText());
    expect(text).toContain('received fps:');
    expect(text).toContain('stream: ');
    expect(text).not.toMatch(/rtsp|https?:|\d+\.\d+\.\d+\.\d+/);
  });

  test('a narrow desktop window does not scroll sideways with the panel open', async ({ page }) => {
    await page.setViewportSize({ width: 1024, height: 700 });
    await openGate(page);
    await page.keyboard.press('Shift+D');
    await expect(page.getByTestId('stats-overlay')).toBeVisible();
    expect(await sideways(page)).toBeLessThanOrEqual(0);
  });
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test('the Stats button opens a sheet, which closes, and nothing scrolls sideways', async ({
    page,
  }) => {
    await openGate(page);
    // On a phone held upright Debug is behind "⋯".
    await openMoreControls(page.getByRole('toolbar', { name: 'Controls of Gate' }));
    await page.getByRole('button', { name: 'Debug' }).click();
    const sheet = page.getByRole('dialog', { name: 'Debug' });
    await expect(sheet).toBeVisible();
    await expect(sheet.getByText('Received fps')).toBeVisible();
    expect(await sideways(page)).toBeLessThanOrEqual(0);
    const box = await sheet.boundingBox();
    expect((box?.x ?? 0) + (box?.width ?? 0)).toBeLessThanOrEqual(375);

    await sheet.getByRole('button', { name: 'Close' }).click();
    await expect(sheet).toBeHidden();
    expect(await sideways(page)).toBeLessThanOrEqual(0);
  });
});
