import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The alert badge on a phone (the mobile project: a touch screen), at 360 px, the narrowest the
 * app supports. The demo box has one camera health names, Workshop.
 */

test('on a 360 px phone the row carries the badge, the tap opens its tip, and nothing scrolls sideways', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 740 });
  await page.goto('./');
  // The cards are behind "System status" in the header's "⋯" on a phone.
  await page.getByRole('button', { name: 'More Live options' }).click();
  await page.getByRole('button', { name: 'System status', exact: true }).click();
  await page
    .getByRole('complementary', { name: 'System status' })
    .getByRole('link', { name: '1 With warnings' })
    .click();

  await expect(page).toHaveURL(/#\/devices\?alerts=with$/);
  const cards = page.getByRole('list', { name: 'Devices' });
  await expect(cards.getByRole('listitem')).toHaveCount(1);
  const badge = cards.getByRole('button', { name: 'Warning on Workshop' });
  await expect(badge).toBeVisible();
  await expectNoSidewaysScroll(page, 'Devices, with alerts');

  // A tap opens the tip (it does not open the camera), inside the screen.
  await badge.tap();
  const tip = page.getByRole('tooltip').filter({ hasText: 'A camera needs its login' });
  await expect(tip).toBeVisible();
  const box = await tip.boundingBox();
  expect(box && box.x).toBeGreaterThanOrEqual(0);
  expect(box && box.x + box.width).toBeLessThanOrEqual(360);
  await expect(page).toHaveURL(/#\/devices\?alerts=with$/);
  await expectNoSidewaysScroll(page, 'Devices, with alerts and the tip open');

  // The unfiltered list has the badge on the same card, and still fits.
  await page.goto('./#/devices');
  await expect(
    page.getByRole('list', { name: 'Devices' }).getByRole('button', { name: /^Warning on / }),
  ).toHaveCount(1);
  await expectNoSidewaysScroll(page, 'Devices');
});

test('on a phone the warning glyph takes the dot’s place: every name starts at the same x, and its 44 px target covers neither the name nor the status', async ({
  page,
}) => {
  await page.goto('./#/devices');
  const list = page.getByRole('list', { name: 'Devices' });
  const names = list.locator('button[data-row-select]');
  await expect(names).toHaveCount(10);
  const starts = await names.evaluateAll((buttons) =>
    buttons.map((button) => Math.round(button.getBoundingClientRect().left)),
  );
  expect(new Set(starts).size, `name starts: ${starts.join(', ')}`).toBe(1);
  // Right after the dot's narrow column: the row's padding, the 20 px mark and one gap, no more.
  const listBox = await list.boundingBox();
  if (!listBox) throw new Error('no list box');
  const [first = Number.NaN] = starts;
  // The list's 1 px border, then 12 + 20 + 12; 1 px more for rounding.
  expect(first - listBox.x).toBeLessThanOrEqual(1 + 12 + 20 + 12 + 1);

  const badge = list.getByRole('button', { name: 'Warning on Workshop' });
  const row = list
    .getByRole('listitem')
    .filter({ has: page.getByRole('button', { name: 'Warning on Workshop' }) });
  const target = await badge.boundingBox();
  const name = await row.locator('button[data-row-select]').boundingBox();
  const status = await row.locator('[data-status]').boundingBox();
  if (!target || !name || !status) throw new Error('no boxes');
  // A finger's target, laid over the row without moving anything.
  expect(target.width).toBeGreaterThanOrEqual(44);
  expect(target.height).toBeGreaterThanOrEqual(44);
  expect(target.x + target.width).toBeLessThanOrEqual(name.x + 0.5);
  expect(target.x + target.width).toBeLessThanOrEqual(status.x);
  // Its row draws no dot: the glyph is the state's mark there.
  await expect(row.locator('[data-lead] > *')).toHaveCount(1);
});

test('at 360 px long models and an Unreachable status never squeeze the names: each keeps 8 characters, and the detail is cut first', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 740 });
  // ?varied=1: the demo's cameras with long names, long ONVIF models and other resolutions.
  await page.goto('./?varied=1#/devices');
  const list = page.getByRole('list', { name: 'Devices' });
  await expect(list.getByRole('button', { name: 'Dock', exact: true })).toBeVisible();

  const rows = await list.locator(':scope > li').evaluateAll((items) =>
    items.map((item) => {
      const name = item.querySelector<HTMLElement>('button[data-row-select]');
      const detail = item.querySelector<HTMLElement>('[data-detail]');
      if (!name || !detail) throw new Error('a row without its name or detail');
      // 8 characters of the name's own font.
      const probe = document.createElement('span');
      probe.style.cssText = 'position:absolute;visibility:hidden;width:8ch';
      name.append(probe);
      const eight = probe.getBoundingClientRect().width;
      probe.remove();
      const cut = (element: HTMLElement) =>
        [element, ...element.querySelectorAll<HTMLElement>('*')].some(
          (node) => node.scrollWidth > node.clientWidth + 1,
        );
      return {
        name: name.textContent,
        width: name.getBoundingClientRect().width,
        eight,
        nameCut: cut(name),
        detailCut: cut(detail),
      };
    }),
  );
  for (const row of rows) {
    expect(row.width, `${String(row.name)} is ${String(row.width)} px`).toBeGreaterThanOrEqual(
      row.eight - 0.5,
    );
  }
  // A short name beside a long model: the model ends in an ellipsis, the name is whole.
  const dock = rows.find((row) => row.name === 'Dock');
  expect(dock).toMatchObject({ nameCut: false, detailCut: true });
  await expectNoSidewaysScroll(page, 'Devices, varied cameras at 360 px');
});
