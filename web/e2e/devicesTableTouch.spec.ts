import { expect, test } from './fixtures';

/*
 * The Devices table on a touch tablet held upright (project `tablet`, 768 x 1024): the name cell's
 * warning is the glyph alone (`AlertBadge` `compact`), and its 44 px target is whole, beside the
 * name's button and never over it. The demo box has one camera health names, Workshop.
 */

test('on a touch tablet the table’s warning glyph keeps a whole 44 px target beside the name, over none of it', async ({
  page,
}) => {
  await page.goto('./#/devices');
  const table = page.getByRole('table', { name: 'Devices' });
  const badge = table.getByRole('button', { name: 'Warning on Workshop' });
  await expect(badge).toBeVisible();

  const boxes = await badge.evaluate((button) => {
    const rect = (element: Element) => element.getBoundingClientRect().toJSON() as DOMRect;
    const cell = button.closest('td');
    const name = cell?.querySelector('button[data-row-select]');
    if (!cell || !name) throw new Error('no name cell');
    return { target: rect(button), cell: rect(cell), name: rect(name) };
  });
  // What the cell lets show of the target: its box clipped by the cell's.
  const shown = {
    width:
      Math.min(boxes.target.right, boxes.cell.right) - Math.max(boxes.target.left, boxes.cell.left),
    height:
      Math.min(boxes.target.bottom, boxes.cell.bottom) - Math.max(boxes.target.top, boxes.cell.top),
  };
  expect(shown.width).toBeGreaterThanOrEqual(44);
  expect(shown.height).toBeGreaterThanOrEqual(44);
  expect(boxes.target.left).toBeGreaterThanOrEqual(boxes.name.right - 0.5);
});
