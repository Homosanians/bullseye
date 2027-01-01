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

/** The demo starts as a new server, which nothing reaches anyone from: here its e-mail does. */
const emailReachesMe = () => {
  // eslint-disable-next-line @typescript-eslint/unbound-method -- called on its response below
  const read = Response.prototype.json;
  Response.prototype.json = async function (this: Response) {
    const answer = (await read.call(this)) as { unreachable?: { channel: string }[] } | null;
    return Array.isArray(answer?.unreachable)
      ? { ...answer, unreachable: answer.unreachable.filter(({ channel }) => channel !== 'email') }
      : answer;
  };
};

for (const [width, height] of [
  [375, 812],
  [768, 1024],
  [1440, 900],
] as const) {
  test(`a vehicle's card makes a filter that tells me of it, with a person beside it, at ${String(width)} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.addInitScript(emailReachesMe);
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
    // What Save makes, in one sentence, on the screen together with Save.
    const sentence = editor.getByTestId('filter-sentence');
    await expect(sentence).toHaveText('Grey van, on any camera. Notifies me.');
    await expect(sentence).toBeInViewport({ ratio: 1 });
    await expect(editor.getByRole('button', { name: 'Save', exact: true })).toBeInViewport({
      ratio: 1,
    });
    await shoot(page, `editor-opens-${String(width)}`);
    await expect(
      names.getByRole('group', { name: 'Vehicles' }).getByRole('checkbox', { name: 'Grey van' }),
    ).toBeChecked();
    await expect(editor.getByRole('switch', { name: 'Notify me' })).toBeChecked();
    await names
      .getByRole('group', { name: 'People' })
      .getByRole('checkbox', { name: 'Person A' })
      .check();
    await expect(sentence).toHaveText('Grey van or Person A, on any camera. Notifies me.');
    await names.scrollIntoViewIfNeeded();
    await shoot(page, `by-name-${String(width)}`);
    await editor.getByRole('switch', { name: 'Notify me' }).scrollIntoViewIfNeeded();
    await shoot(page, `by-name-notify-${String(width)}`);
    // Turned off, the sentence is longer: it may take a second line, whose room is kept for it.
    const tall = (await sentence.boundingBox())?.height;
    await editor.getByRole('switch', { name: 'Notify me' }).click();
    await expect(sentence).toHaveText('Grey van or Person A, on any camera. Does not notify me.');
    expect((await sentence.boundingBox())?.height).toBe(tall);
    await editor.getByRole('switch', { name: 'Notify me' }).click();
    // In a pause it says until when, in the same room; and so it does before Save.
    // Its list is in its row; where the row is narrow, in a sheet of its own.
    const inRow = editor.getByRole('combobox', { name: 'Pause' });
    const row = editor.getByRole('button', { name: /^Pause .*Change$/ });
    const sheet = page.getByRole('dialog', { name: 'Pause' });
    const sheeted = !(await inRow.isVisible());
    if (sheeted) await row.click();
    await (sheeted ? sheet.getByRole('combobox', { name: 'Pause' }) : inRow).click();
    await page.getByRole('option', { name: 'For 8 hours' }).click();
    if (sheeted) await sheet.getByRole('button', { name: 'Done' }).click();
    await expect(sentence).toHaveText(
      /^Grey van or Person A, on any camera\. Paused until \d+ \w+ \d{4}, \d\d:\d\d\.$/,
    );
    expect((await sentence.boundingBox())?.height).toBe(tall);
    await sentence.scrollIntoViewIfNeeded();
    await shoot(page, `paused-${String(width)}`);
    await editor.getByRole('switch', { name: 'Notify me' }).click();
    await editor.getByRole('switch', { name: 'Notify me' }).click();
    await expect(sentence).toHaveText('Grey van or Person A, on any camera. Notifies me.');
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
    // It opens to be changed, not its results alone.
    await card.getByRole('button', { name: 'Open filter for Grey van' }).click();
    await expect(editor.getByTestId('filter-sentence')).toHaveText(
      'Grey van, on any camera. Notifies me.',
    );
    await expect(page).not.toHaveURL(/edit=/);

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

for (const [width, height] of [
  [375, 812],
  [768, 1024],
  [1440, 900],
] as const) {
  test(`a stored filter with a list and an empty new one say what they do at ${String(width)} px`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./?modules=faces,plates#/events');
    if (width === 1440) await page.getByRole('button', { name: 'New filter' }).click();
    else {
      await page.getByRole('button', { name: /^Saved filter/ }).click();
      await page.getByRole('menuitem', { name: 'New filter' }).click();
    }
    const fresh = page.getByRole('region', { name: 'New filter: conditions' });
    await expect(fresh.getByTestId('filter-sentence')).toHaveText(
      'Every event, on any camera. Does not notify me.',
    );
    // The count comes a moment later, into a line that is kept for it.
    const where = fresh.getByRole('group', { name: 'Where' });
    const stood = (await where.boundingBox())?.y;
    await expect(fresh.getByText(/^Would have matched/)).toBeVisible();
    expect((await where.boundingBox())?.y).toBe(stood);
    await shoot(page, `new-empty-${String(width)}`);
    await expectNoSidewaysScroll(page, `an empty new filter at ${String(width)}`);

    await fresh.getByRole('textbox', { name: 'Name' }).fill('Staff seen');
    const made = page.getByRole('region', { name: /: conditions$/ });
    await made.getByRole('button', { name: 'Add condition' }).click();
    await page.getByRole('menuitem', { name: 'On a list' }).click();
    await made
      .getByRole('region', { name: 'On a list' })
      .getByRole('group', { name: 'Face lists' })
      .getByRole('checkbox', { name: 'Staff' })
      .check();
    await made.getByRole('button', { name: 'Save', exact: true }).click();
    await expect(page).toHaveURL(/filter=/);

    // Stored, and opened to be changed from another page.
    const saved = new URL(page.url()).hash;
    await page.evaluate(() => {
      window.location.hash = '#/plates/vehicles';
    });
    await expect(page.getByRole('region', { name: 'Grey van' })).toBeVisible();
    await page.evaluate((hash) => {
      window.location.hash = `${hash}&edit=1`;
    }, saved);
    const stored = page.getByRole('region', { name: 'Staff seen: conditions' });
    const sentence = stored.getByTestId('filter-sentence');
    await expect(sentence).toHaveText('On Staff, on any camera. Does not notify me.');
    await expect(sentence).toBeInViewport({ ratio: 1 });
    await shoot(page, `stored-list-${String(width)}`);
    await expectNoSidewaysScroll(page, `a stored filter at ${String(width)}`);

    // Turning Notify me changes the words, not where the page stands.
    const tall = (await sentence.boundingBox())?.height;
    await stored.getByRole('switch', { name: 'Notify me' }).click();
    await expect(sentence).toHaveText(
      'On Staff, on any camera. Does not notify me: no device is set up.',
    );
    expect((await sentence.boundingBox())?.height).toBe(tall);
  });
}

test('an editor opened from an address and left does not come back as a dialog in a narrower window', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto('./#/events?filter=rule-gate&edit=1');
  const editor = page.getByRole('region', { name: /: conditions$/ });
  await expect(editor).toBeVisible();
  await page.getByRole('button', { name: 'Back to the results' }).click();
  await expect(editor).toBeHidden();
  await page.setViewportSize({ width: 768, height: 1024 });
  // The narrower page's own picker is drawn, and nothing over it.
  await expect(page.getByRole('button', { name: /^Saved filter/ })).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(0);
});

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

test('a tablet that is turned keeps a closed editor closed, and a filter that is gone opens none', async ({
  page,
}) => {
  await page.setViewportSize({ width: 820, height: 1180 });
  await page.goto('./?modules=faces,plates#/events?filter=no-such-filter&edit=1');
  await expect(page.getByText('That filter is no longer listed')).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectNoSidewaysScroll(page, 'a gone filter at 820');
  await shoot(page, 'gone-820');

  await page.evaluate(() => {
    window.location.hash = '#/plates/vehicles';
  });
  const card = page.getByRole('region', { name: 'Grey van' });
  await card.getByRole('button', { name: 'New filter for Grey van' }).click();
  await page
    .getByRole('region', { name: 'Grey van: conditions' })
    .getByRole('button', { name: 'Save', exact: true })
    .click();
  await expect(page).toHaveURL(/filter=/);
  await page.evaluate(() => {
    window.location.hash = '#/plates/vehicles';
  });
  await card.getByRole('button', { name: 'Open filter for Grey van' }).click();
  const dialog = page.getByRole('dialog', { name: 'Grey van' });
  await expect(dialog).toBeVisible();

  // Turned while it is open, the same filter is edited beside the lists.
  await page.setViewportSize({ width: 1180, height: 820 });
  await expect(dialog).toHaveCount(0);
  const back = page.getByRole('button', { name: 'Back to the results' });
  await expect(back).toBeVisible();
  await back.click();
  await page.setViewportSize({ width: 820, height: 1180 });
  await expect(page.getByRole('button', { name: /^Saved filter/ })).toBeVisible();
  await expect(dialog).toHaveCount(0);

  // The question before the vehicle is deleted says what comes of the filter.
  await page.evaluate(() => {
    window.location.hash = '#/plates/vehicles';
  });
  await card.getByRole('button', { name: 'Delete' }).click();
  await expect(
    page.getByText('Any filter that names Grey van stays, and finds nothing new for that name.'),
  ).toBeVisible();
  await shoot(page, 'delete-820');
});
