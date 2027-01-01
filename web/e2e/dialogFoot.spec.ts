import { expect, test } from './fixtures';

/*
 * A dialog whose content keeps a foot in sight (the filter editor below a wide screen): the foot ends
 * where the dialog ends, in the dialog's own surface, so nothing of the page shows under it.
 */

for (const [width, height] of [
  [375, 812],
  [768, 1024],
] as const) {
  test(`at ${String(width)} px the filter editor's foot ends with its dialog, wherever it is scrolled`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./#/events?newFilterFor=vehicle-van&newFilterName=Grey+van');
    const dialog = page.getByRole('dialog', { name: 'New filter' });
    const save = dialog.getByRole('group', { name: 'Save' });
    await expect(save.getByRole('button', { name: 'Save', exact: true })).toBeVisible();
    await expect(dialog.getByRole('switch', { name: 'Notify me' })).toBeAttached();

    for (const at of ['start', 'middle', 'end'] as const) {
      const gap = await save.evaluate((row, where) => {
        const box = row.closest<HTMLElement>('[role="dialog"]');
        const foot = row.parentElement;
        if (box === null || foot === null) throw new Error('no dialog');
        const most = box.scrollHeight - box.clientHeight;
        box.scrollTop = where === 'start' ? 0 : where === 'end' ? most : most / 2;
        const inner = box.getBoundingClientRect().top + box.clientTop + box.clientHeight;
        return {
          scrolls: most > 0,
          under: Math.round(inner - foot.getBoundingClientRect().bottom),
          surface: getComputedStyle(foot).backgroundColor === getComputedStyle(box).backgroundColor,
        };
      }, at);
      expect(gap.scrolls, 'the dialog scrolls').toBe(true);
      expect(gap.under, `what shows under the foot at the ${at}`).toBeLessThanOrEqual(0);
      expect(gap.surface, 'the foot is of the dialog').toBe(true);
      // Its buttons keep the room a dialog gives what stands last in it.
      await expect(save.getByRole('button', { name: 'Save', exact: true })).toBeInViewport({
        ratio: 1,
      });
    }
  });
}

/** A phone's home indicator, which the page may not put a button under. */
const HOME_BAR = 34;

for (const [where, width, height] of [
  ['a phone', 375, 812],
  ['the Filters sheet of a tablet', 768, 1024],
] as const) {
  test(`on ${where} the filter editor's foot keeps its buttons over the home bar and lies over nothing`, async ({
    page,
  }) => {
    const device = await page.context().newCDPSession(page);
    await device.send('Emulation.setSafeAreaInsetsOverride', { insets: { bottom: HOME_BAR } });
    await page.setViewportSize({ width, height });
    if (width === 375)
      await page.goto('./#/events?newFilterFor=vehicle-van&newFilterName=Grey+van');
    else {
      await page.goto('./#/events');
      await page.getByRole('button', { name: /^Saved filter/ }).click();
      await page.getByText(/^Edit conditions/).click();
      await page.getByRole('button', { name: /^Conditions/ }).click();
    }
    const save = page.getByRole('dialog').getByRole('group', { name: 'Save' });
    await expect(save).toBeVisible();
    await expect(page.getByRole('switch', { name: 'Notify me' })).toBeAttached();
    for (const at of ['start', 'end'] as const) {
      const room = await save.evaluate((row, to) => {
        const box = row.closest<HTMLElement>('[role="dialog"]');
        const foot = row.parentElement;
        if (!box || !foot) throw new Error('no dialog');
        box.scrollTop = to === 'start' ? 0 : box.scrollHeight;
        // What comes after the editor in the sheet: the filters under it, its button.
        let above: Element = foot;
        while (above !== box && above.nextElementSibling === null && above.parentElement !== null)
          above = above.parentElement;
        const next = above === box ? null : above.nextElementSibling;
        return {
          under: box.getBoundingClientRect().bottom - row.getBoundingClientRect().bottom,
          covers:
            next === null || to === 'start'
              ? 0
              : foot.getBoundingClientRect().bottom - next.getBoundingClientRect().top,
        };
      }, at);
      if (at === 'start' || width === 375)
        expect(room.under, `room under the buttons at the ${at}`).toBeGreaterThanOrEqual(HOME_BAR);
      expect(Math.round(room.covers), 'what the foot lies over').toBeLessThanOrEqual(0);
    }
  });
}
