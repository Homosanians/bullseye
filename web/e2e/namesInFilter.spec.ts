import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * "Tell me when my car comes" from the car's own card, and a person beside it in the same filter, at
 * a phone's, a tablet's and a wide width. SHOTS_DIR (a local run's choice) keeps pictures for a
 * review, SHOTS_DARK in the dark theme.
 */

const shots = process.env.SHOTS_DIR;

async function shoot(page: Page, name: string) {
  if (shots) await page.screenshot({ path: `${shots}/${name}.png`, animations: 'disabled' });
}

test.use({ colorScheme: process.env.SHOTS_DARK ? 'dark' : 'light' });

for (const [width, height] of [
  [375, 812],
  [768, 1024],
  [1440, 900],
] as const) {
  test(`a vehicle's card makes a filter that tells me of it, with a person beside it, at ${String(width)} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./?modules=faces,plates#/plates/vehicles');
    const card = page.getByRole('region', { name: 'Grey van' });
    await expect(card.getByRole('button', { name: 'New filter for Grey van' })).toBeVisible();
    await expectNoSidewaysScroll(page, `#/plates/vehicles at ${String(width)}`);
    await shoot(page, `vehicle-new-${String(width)}`);

    // New filter, Save: two presses from the card to being told.
    await card.getByRole('button', { name: 'New filter for Grey van' }).click();
    const editor = page.getByRole('region', { name: 'Grey van: conditions' });
    const names = editor.getByRole('region', { name: 'By name' });
    await expect(names).toBeVisible();
    await shoot(page, `editor-opens-${String(width)}`);
    await expect(
      names.getByRole('group', { name: 'Vehicles' }).getByRole('checkbox', { name: 'Grey van' }),
    ).toBeChecked();
    await expect(editor.getByRole('switch', { name: 'Notify me' })).toBeChecked();
    await names
      .getByRole('group', { name: 'People' })
      .getByRole('checkbox', { name: 'Person A' })
      .check();
    await names.scrollIntoViewIfNeeded();
    await shoot(page, `by-name-${String(width)}`);
    await editor.getByRole('switch', { name: 'Notify me' }).scrollIntoViewIfNeeded();
    await shoot(page, `by-name-notify-${String(width)}`);
    await names
      .getByRole('group', { name: 'People' })
      .getByRole('checkbox', { name: 'Person A' })
      .uncheck();
    await editor.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page).toHaveURL(/filter=/);

    // Made once: the card now leads to it.
    await page.evaluate(() => {
      window.location.hash = '#/plates/vehicles';
    });
    await expect(card.getByRole('button', { name: 'Open filter for Grey van' })).toBeVisible();
    await shoot(page, `vehicle-open-${String(width)}`);

    await page.evaluate(() => {
      window.location.hash = '#/faces';
    });
    await page.getByRole('tab', { name: 'People' }).click();
    const person = page.getByRole('region', { name: 'Person A', exact: true });
    const listed = page
      .getByRole('list', { name: 'People' })
      .getByRole('button', { name: /^Person A/ });
    await listed.or(person).first().waitFor();
    if (!(await person.isVisible())) await listed.click();
    await expect(person.getByRole('button', { name: 'New filter for Person A' })).toBeVisible();
    await expectNoSidewaysScroll(page, `#/faces at ${String(width)}`);
    await shoot(page, `person-new-${String(width)}`);

    // The same from the person's page.
    await person.getByRole('button', { name: 'New filter for Person A' }).click();
    const theirs = page.getByRole('region', { name: 'Person A: conditions' });
    await expect(theirs.getByRole('switch', { name: 'Notify me' })).toBeChecked();
    await theirs.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page).toHaveURL(/filter=/);
    await page.evaluate(() => {
      window.location.hash = '#/faces';
    });
    await page.getByRole('tab', { name: 'People' }).click();
    await listed.or(person).first().waitFor();
    if (!(await person.isVisible())) await listed.click();
    await expect(person.getByRole('button', { name: 'Open filter for Person A' })).toBeVisible();
    await shoot(page, `person-open-${String(width)}`);
  });
}

test('a phone makes a filter from the picker, within reach of the thumb', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./?modules=faces,plates#/events');
  await page.getByRole('button', { name: /^Saved filter/ }).click();
  const make = page.getByRole('menuitem', { name: 'New filter' });
  await expect(make).toBeVisible();
  await page.waitForTimeout(400);
  await shoot(page, 'picker-375');
  // The lower half of the screen, a finger high.
  const box = await make.boundingBox();
  expect(box?.y).toBeGreaterThan(812 / 2);
  expect(box?.height).toBeGreaterThanOrEqual(44);
  await make.click();
  await expect(page.getByRole('region', { name: 'New filter: conditions' })).toBeVisible();
  await expectNoSidewaysScroll(page, '#/events, a new filter at 375');
});
