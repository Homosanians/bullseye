import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * A tablet, or a phone, that is turned while a filter is being changed. The editor's place is another
 * (a dialog, the middle column), the draft and the place in it are not.
 */

const SIZES = {
  'a tablet': [
    { width: 768, height: 1024 },
    { width: 1024, height: 768 },
  ],
  'a large tablet': [
    { width: 820, height: 1180 },
    { width: 1180, height: 820 },
  ],
  'a phone': [
    { width: 375, height: 812 },
    { width: 812, height: 375 },
  ],
} as const;

const editor = (page: Page) => page.getByRole('region', { name: 'New filter: conditions' });
const nameOf = (page: Page) => editor(page).getByRole('textbox', { name: 'Name' });

for (const [what, [upright, lying]] of Object.entries(SIZES)) {
  test(`${what} that is turned and turned back keeps the draft of a filter and the field`, async ({
    page,
  }) => {
    await page.setViewportSize(upright);
    await page.goto('./#/events?newFilter=notify');
    const person = editor(page).getByRole('button', { name: 'Person', exact: true });
    await person.click();
    await nameOf(page).fill('Gate at night');
    for (const size of [lying, upright]) {
      await page.setViewportSize(size);
      await expect(nameOf(page)).toHaveValue('Gate at night');
      await expect(nameOf(page)).toBeFocused();
      await expect(nameOf(page)).toBeInViewport();
      await expect(person).toHaveAttribute('aria-pressed', 'true');
      expect(
        await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth),
      ).toBeLessThanOrEqual(0);
    }
  });
}

test('the question about leaving is on top, and can be answered, after a turn', async ({
  page,
}) => {
  const [upright, lying] = SIZES['a large tablet'];
  await page.setViewportSize(lying);
  await page.goto('./#/events?newFilter=notify');
  await nameOf(page).fill('Gate at night');
  await page.getByRole('button', { name: 'Back to the results' }).click();
  const question = page.getByRole('dialog', { name: 'Leave the filter?' });
  for (const size of [upright, lying, upright]) {
    await page.setViewportSize(size);
    await expect(question).toBeVisible();
  }
  await question.getByRole('button', { name: 'Keep editing' }).click();
  await expect(question).toHaveCount(0);
  await expect(nameOf(page)).toHaveValue('Gate at night');
  await page.getByRole('button', { name: 'Close' }).first().click();
  await question.getByRole('button', { name: 'Discard changes' }).click();
  await expect(editor(page)).toHaveCount(0);
});
