import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * "Either my family or my cars, only in Away" as one filter: On a list shows the lists of both
 * modules that have them, in one card, on a phone, a tablet and a wide screen. SHOTS_DIR (a local
 * run's choice) keeps pictures for a review.
 */

const shots = process.env.SHOTS_DIR;

async function shoot(page: Page, name: string) {
  if (shots) await page.screenshot({ path: `${shots}/${name}.png` });
}

/** Shows the filter's editor where the width has it: in the page, or from the Filters sheet of a phone and a tablet. */
async function openEditor(page: Page, name: string) {
  const editor = page.getByRole('region', { name: `${name}: conditions` });
  const menu = page.getByRole('button', { name: /^Saved filter/ });
  const edit = page.getByRole('button', { name: `Edit ${name}` });
  await editor.or(menu).or(edit).first().waitFor();
  if (await editor.isVisible()) return editor;
  const sheet = page.getByRole('dialog', { name: 'Filters' });
  if ((await menu.isVisible()) && !(await sheet.isVisible())) {
    await menu.click();
    await page.getByRole('menuitem', { name: /^Edit conditions/ }).click();
  }
  await editor.or(edit).first().waitFor();
  if (!(await editor.isVisible())) {
    await edit.focus();
    await edit.click();
  }
  await expect(editor).toBeVisible();
  return editor;
}

test('one filter takes a face list and a plate list, only in Away, and notifies me', async ({
  page,
}) => {
  await page.goto('./?modules=faces,plates#/events');
  await page
    .getByRole('navigation', { name: 'Filters' })
    .getByRole('button', { name: 'New filter' })
    .click();
  const editor = page.getByRole('region', { name: /: conditions$/ });
  await editor.getByRole('textbox', { name: 'Name' }).fill('Family or cars');
  await editor.getByRole('button', { name: 'Add condition' }).click();
  await page.getByRole('menuitem', { name: 'On a list' }).click();
  const card = editor.getByRole('region', { name: 'On a list' });
  for (const group of ['Face lists', 'Plate lists'])
    await card.getByRole('group', { name: group }).getByRole('checkbox', { name: 'Staff' }).check();
  await editor
    .getByRole('region', { name: 'Mode' })
    .getByRole('checkbox', { name: 'Away' })
    .check();
  await editor.getByRole('switch', { name: 'Notify me' }).click();
  await editor.getByRole('button', { name: 'Save', exact: true }).click();

  // Saved, it opens as it was made, at every width.
  await expect(page).toHaveURL(/filter=/);
  await expect(
    page
      .getByRole('navigation', { name: 'Filters' })
      .getByRole('button', { name: /^Family or cars.*, notifies you/ }),
  ).toBeVisible();
  for (const [width, height] of [
    [1440, 900],
    [768, 1024],
    [375, 812],
  ] as const) {
    await page.setViewportSize({ width, height });
    const editor = await openEditor(page, 'Family or cars');
    const card = editor.getByRole('region', { name: 'On a list' });
    await card.scrollIntoViewIfNeeded();
    for (const group of ['Face lists', 'Plate lists'])
      await expect(
        card.getByRole('group', { name: group }).getByRole('checkbox', { name: 'Staff' }),
      ).toBeChecked();
    // Only in Away, and I am told of it.
    const mode = editor.getByRole('region', { name: 'Mode' });
    await expect(mode.getByRole('checkbox', { name: 'Away' })).toBeChecked();
    await expect(mode.getByRole('checkbox', { name: 'Home' })).not.toBeChecked();
    await expect(editor.getByRole('switch', { name: 'Notify me' })).toBeChecked();
    await expectNoSidewaysScroll(page, `#/events at ${String(width)}`);
    await shoot(page, `both-lists-${String(width)}`);
  }
});
