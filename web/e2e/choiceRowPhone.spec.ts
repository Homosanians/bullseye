import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { fontsReady } from './boxes';

/*
 * A choice row is one button: on a phone a press anywhere on a "label … value"
 * row opens its choice, between the label and the value and on its note too, while its (i) keeps
 * its whole 44 px touch target. Checked by what the page itself finds under a point.
 */

/** What is under a point: the choice row's button, an (i), or something else. */
async function hitAt(page: Page, x: number, y: number): Promise<string> {
  return page.evaluate(
    ([px, py]) => {
      const hit = document.elementFromPoint(px ?? 0, py ?? 0);
      if (hit?.closest('[data-setting-summary]')) return 'row';
      const button = hit?.closest('button');
      if (button?.getAttribute('aria-label')?.startsWith('More about')) return 'info';
      return hit ? `${hit.tagName.toLowerCase()}.${hit.className}` : 'nothing';
    },
    [x, y],
  );
}

async function box(locator: Locator) {
  const found = await locator.boundingBox();
  if (!found) throw new Error('no box');
  return found;
}

async function openRow(page: Page, url: string, path: string): Promise<Locator> {
  await page.goto(url);
  const row = page.locator(`[data-setting-path="${path}"]`);
  await expect(row).toHaveAttribute('data-placement', 'sheet');
  await row.scrollIntoViewIfNeeded();
  await fontsReady(page);
  return row;
}

for (const [url, path] of [
  ['./#/settings/time', 'time.date_format'],
  ['./#/settings/cameras', 'autotrack.aim'],
] as const) {
  test(`a press between the label and the value, and on the note, opens the choice (${path})`, async ({
    page,
  }) => {
    const row = await openRow(page, url, path);
    const label = await box(row.locator('[id$="-label"]'));
    const value = await box(row.locator('[data-setting-summary]'));
    const middle = label.y + label.height / 2;
    // The gap between the label's words and the value.
    expect(await hitAt(page, (label.x + label.width + value.x) / 2, middle)).toBe('row');
    // The note under them, its words and the room beside them.
    const note = await box(row.locator('[id$="-note"]').first());
    expect(await hitAt(page, note.x + 4, note.y + note.height / 2)).toBe('row');
    expect(await hitAt(page, note.x + note.width / 2, note.y + note.height / 2)).toBe('row');

    await page.mouse.click((label.x + label.width + value.x) / 2, middle);
    await expect(page.getByRole('dialog')).toBeVisible();
  });
}

test("a choice row's (i) keeps its whole 44 px touch target", async ({ page }) => {
  const row = await openRow(page, './#/settings/recording', 'events.pre_roll');
  const info = await box(row.getByRole('button', { name: /^More about / }));
  const x = info.x + info.width / 2;
  const y = info.y + info.height / 2;
  expect(info.width).toBeGreaterThanOrEqual(44);
  for (const [dx, dy] of [
    [0, 0],
    [-20, 0],
    [20, 0],
    [0, -20],
    [0, 20],
  ] as const) {
    expect(await hitAt(page, x + dx, y + dy), `(i) at ${String(dx)}, ${String(dy)}`).toBe('info');
  }
});
