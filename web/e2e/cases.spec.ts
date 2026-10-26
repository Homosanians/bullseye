import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectBoxesKept, fontsReady, settledBoxes } from './boxes';
import { boxOf, expectNoSidewaysScroll } from './layout';

/*
 * Cases in the built app with the mocked box: a clip added from the one-camera view in Playback,
 * the case opened from the toast, a share link made and revoked. Runs on the desktop and on the
 * phone project (playwright.config.ts): the steps are the same, and the checks of size and of
 * sideways scrolling apply to both.
 */

const HOUR = 3_600_000;
const bar = (page: Page) => page.getByRole('toolbar', { name: 'Controls of Gate' });

async function openPlayback(page: Page) {
  await page.goto(`./#/live/gate?at=${Date.now() - 3 * HOUR}`);
  await expect(bar(page)).toBeVisible();
  await fontsReady(page);
}

test('a clip is added from the one-camera view, opened in its case, shared and the link revoked', async ({
  page,
}) => {
  await openPlayback(page);
  const button = bar(page).getByRole('button', { name: 'Add to case' });
  await expect(button).toBeVisible();
  await expect(button).toBeEnabled();
  const touch = await page.evaluate(() => window.matchMedia('(pointer: coarse)').matches);
  if (touch) expect((await boxOf(button)).height).toBeGreaterThanOrEqual(44);

  // The other buttons of the bar stay where they were while the clip is chosen and added.
  const slots = () =>
    bar(page)
      .getByRole('button')
      .evaluateAll((all) =>
        all
          .filter(
            (each) => !['Add to case', 'Clip'].includes(each.getAttribute('aria-label') ?? ''),
          )
          .map((each) => {
            const box = each.getBoundingClientRect();
            return [box.x, box.y, box.width, box.height];
          }),
      );
  const before = await settledBoxes(slots);

  // "Add to case" selects a clip on the time scale first (a minute around the playhead); the
  // commit bar's "Add to case" opens the dialog with it.
  await button.click();
  const clipBar = page.getByRole('group', { name: 'Clip' });
  await expect(clipBar).toBeVisible();
  await clipBar.getByRole('button', { name: 'Add to case' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add to case' });
  await expect(dialog).toBeVisible();
  await expectNoSidewaysScroll(page, 'the add-to-case dialog');
  if (touch) {
    for (const name of ['Cancel', 'Add']) {
      const target = dialog.getByRole('button', { name, exact: true });
      expect((await boxOf(target)).height, name).toBeGreaterThanOrEqual(44);
    }
  }
  const start = dialog.getByLabel('Start');
  const end = dialog.getByLabel('End');
  await expect(start).not.toHaveValue('');
  const length = await page.evaluate(
    ([from, to]) => new Date(to ?? '').getTime() - new Date(from ?? '').getTime(),
    [await start.inputValue(), await end.inputValue()],
  );
  expect(length).toBe(60_000);

  await dialog.getByRole('combobox', { name: 'Case' }).click();
  await page.getByRole('option', { name: 'New case…' }).click();
  await dialog.getByLabel('Title of the new case').fill('Gate visitor');
  await dialog.getByLabel('Note').fill('Rings the bell');
  await dialog.getByRole('button', { name: 'Add' }).click();

  await expect(dialog).toHaveCount(0);
  await expectBoxesKept(slots, before, 'the bar buttons');
  const toast = page.locator('[data-toasts]').filter({ hasText: 'Added to Gate visitor' });
  await expect(toast).toBeVisible();
  await toast.getByRole('link', { name: 'Open the case' }).click();

  await expect(page).toHaveURL(/#\/cases\/gate-visitor$/);
  await expect(page.getByRole('textbox', { name: 'Case title' })).toHaveValue('Gate visitor');
  await expect(page.getByRole('textbox', { name: /^Note for the clip/ })).toHaveValue(
    'Rings the bell',
  );
  await expect(page.getByRole('link', { name: /^Play the clip from Gate/ })).toBeVisible();
  await expectNoSidewaysScroll(page, 'the case page');
  if (touch) {
    for (const target of [
      page.getByRole('link', { name: /^Play the clip/ }).first(),
      page.getByRole('button', { name: /^Remove the clip/ }).first(),
    ]) {
      expect((await boxOf(target)).height).toBeGreaterThanOrEqual(44);
    }
  }

  await page.getByRole('button', { name: 'Share link' }).click();
  await page.getByRole('button', { name: 'Create link' }).click();
  const link = page.getByRole('textbox', { name: 'Share link' });
  await expect(link).toHaveValue(/\/#\/share\//);
  await expect(page.getByText(/on at most 1 device, if they can reach this server/)).toBeVisible();
  await expectNoSidewaysScroll(page, 'the share panel');
  if (touch) {
    for (const name of ['Copy', 'Create link', 'Revoke']) {
      const target = page.getByRole('button', { name: new RegExp(`^${name}`) }).first();
      if (await target.isVisible()) expect((await boxOf(target)).height).toBeGreaterThanOrEqual(44);
    }
  }

  const list = page.getByRole('list', { name: 'Share links' });
  await expect(list.getByText('Active')).toBeVisible();
  await list.getByRole('button', { name: /^Revoke/ }).click();
  await expect(list.getByText('Revoked')).toBeVisible();
  await expect(link).toHaveCount(0);
});

test('Play on a clip opens the camera in Playback at its start, and Back returns to the case', async ({
  page,
}) => {
  await page.goto('./#/cases/shed-break-in');
  const play = page.getByRole('link', { name: /^Play the clip from Shed/ }).first();
  await expect(play).toBeVisible();
  await play.click();

  await expect(page).toHaveURL(/#\/live\/shed\?at=\d+$/);
  // The mocked box has no camera `shed` in its device list (mockPhase1b.ts seeds clips for it), so the view itself is not asserted.
  await expect(page.getByRole('textbox', { name: 'Case title' })).toHaveCount(0);

  await page.goBack();
  await expect(page).toHaveURL(/#\/cases\/shed-break-in$/);
  await expect(page.getByRole('textbox', { name: 'Case title' })).toHaveValue('Shed break-in');
});

test('the case list opens a case and a case can be made from it', async ({ page }) => {
  await page.goto('./#/cases');
  await expect(page.getByRole('link', { name: 'Shed break-in' })).toBeVisible();
  await expectNoSidewaysScroll(page, 'the case list');
  // A case's title takes our tokens, never the browser's link blue, visited purple or underline:
  // the table's name text (primary) on a desktop; the phone's cards style their own.
  const look = await page.getByRole('link', { name: 'Shed break-in' }).evaluate((link) => {
    const probe = document.createElement('span');
    probe.style.color = 'var(--color-text-primary)';
    link.parentElement?.append(probe);
    const primary = getComputedStyle(probe).color;
    probe.remove();
    const style = getComputedStyle(link);
    return {
      inTable: link.closest('td') !== null,
      color: style.color,
      primary,
      line: style.textDecorationLine,
    };
  });
  expect(look.line).toBe('none');
  expect(look.color).not.toBe('rgb(0, 0, 238)');
  if (look.inTable) expect(look.color).toBe(look.primary);

  await page.getByRole('button', { name: /New case/ }).click();
  await page.getByLabel('Title').fill('Parked car');
  await page.getByRole('button', { name: 'Create case' }).click();
  await expect(page).toHaveURL(/#\/cases\/parked-car$/);
  await expect(page.getByText('No clips yet.')).toBeVisible();
});
