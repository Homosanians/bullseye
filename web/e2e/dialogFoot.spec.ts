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
