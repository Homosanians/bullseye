import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectBoxKept, fontsReady, settledBox, type Box } from './boxes';

/*
 * PTZ in the one-camera view, in a real browser on the mocked box. The box answers in memory, so what the page sent
 * is read from `window.__ptzLog` (see main.tsx): the PTZ requests in order. The mocked Yard reports where it points
 * and goes to positions; it is untested until the self-test has run, and only then offers saving.
 */

const sent = (page: Page) =>
  page.evaluate(() => (window as unknown as { __ptzLog: string[] }).__ptzLog);
const moves = async (page: Page) =>
  (await sent(page)).filter((line) => line.startsWith('POST move'));

async function showPtz(page: Page) {
  await page.goto('./#/live/yard');
  const ptz = page.getByRole('button', { name: 'PTZ', exact: true });
  await expect(ptz).toBeVisible();
  await ptz.click();
  await expect(page.getByRole('application', { name: 'PTZ pad' })).toBeVisible();
}

test('dragging the pad sends moves while held and a Stop the moment it is let go', async ({
  page,
}) => {
  await showPtz(page);
  const pad = page.getByRole('application', { name: 'PTZ pad' });
  const box = await pad.boundingBox();
  if (!box) throw new Error('the pad has no box');
  const centre = { x: box.x + box.width / 2, y: box.y + box.height / 2 };

  await page.mouse.move(centre.x, centre.y);
  await page.mouse.down();
  await page.mouse.move(centre.x + box.width * 0.4, centre.y - box.height * 0.1, { steps: 4 });
  // Held longer than one resend (300 ms), so the move is sent again.
  await expect
    .poll(async () => (await moves(page)).length, { timeout: 5000 })
    .toBeGreaterThanOrEqual(2);
  expect((await sent(page)).some((line) => line.startsWith('POST stop'))).toBe(false);
  const first = (await moves(page))[0] ?? '';
  expect(first).toContain('"timeoutMs":1000');
  expect(Number(/"pan":([\d.]+)/.exec(first)?.[1])).toBeGreaterThan(0);

  await page.mouse.up();
  // A let-go Stop says so (the box then keeps a tap's shortest move).
  await expect.poll(async () => (await sent(page)).at(-1)).toMatch(/^POST stop([?]letGo=true)?$/);
  const after = (await moves(page)).length;
  // The count stays put across two resend intervals: three samples, 650 ms apart.
  const samples: number[] = [];
  await expect
    .poll(
      async () => {
        samples.push((await moves(page)).length);
        return samples.length;
      },
      { intervals: [650], timeout: 5000 },
    )
    .toBeGreaterThanOrEqual(3);
  expect(samples.every((count) => count === after)).toBe(true);
});

test('the arrow keys move the camera while held and stop it on release', async ({ page }) => {
  await showPtz(page);
  const pad = page.getByRole('application', { name: 'PTZ pad' });
  await pad.focus();
  await page.keyboard.down('ArrowRight');
  await expect.poll(async () => (await moves(page)).length).toBeGreaterThanOrEqual(1);
  await page.keyboard.up('ArrowRight');
  // A let-go Stop says so (the box then keeps a tap's shortest move).
  await expect.poll(async () => (await sent(page)).at(-1)).toMatch(/^POST stop([?]letGo=true)?$/);
});

test('going to a preset sends the camera there, and says nothing when it arrived', async ({
  page,
}) => {
  await showPtz(page);
  const panel = page.getByTestId('ptz-panel');
  await panel.getByRole('button', { name: /^Door/ }).click();
  await expect
    .poll(async () => (await sent(page)).some((line) => /^POST presets\/.*\/go$/.test(line)))
    .toBe(true);
  // Only a move that failed has words (PtzPanel).
  await page.waitForTimeout(500);
  await expect(panel.getByRole('status')).toBeEmpty();
});

test('a double-click on the picture centres the camera instead of zooming it', async ({ page }) => {
  await showPtz(page);
  await page
    .getByRole('group', { name: /^Picture of Yard/ })
    .dblclick({ position: { x: 700, y: 120 } });
  await expect
    .poll(async () => (await sent(page)).find((line) => line.startsWith('POST center')))
    .toMatch(/"x":0\.\d+,"y":0\.\d+/);
  await expect(page.getByRole('button', { name: 'Zoom', exact: true })).toHaveAttribute(
    'title',
    'Digital zoom, 1×',
  );
});

test('the self-test from Settings, then save, rename and delete a preset, with the confirmation of what uses it', async ({
  page,
}) => {
  // The self-test, from the camera's Settings.
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  const camera = page.getByRole('dialog', { name: 'Yard' });
  await camera.getByRole('tab', { name: 'Settings' }).click();
  await camera.getByRole('button', { name: 'Run PTZ self-test…' }).click();
  const consent = page.getByRole('dialog', { name: 'Run PTZ self-test' });
  await expect(consent).toContainText('moves the camera');
  await expect(consent).toContainText('one test preset stays on it');
  await consent.getByRole('button', { name: 'Run the test' }).click();
  const result = page.getByRole('dialog', { name: 'PTZ self-test result' });
  await expect(result).toContainText('Saves presets');
  await result.getByRole('button', { name: 'Done' }).click();
  await expect(camera.getByText('Not tested yet.')).toHaveCount(0);
  // The camera's own return-home time, so that its home is something that is used.
  await camera.getByRole('spinbutton', { name: 'Return home after idle' }).fill('60');
  await camera.getByRole('button', { name: 'Save' }).click();
  await expect(camera.getByRole('button', { name: 'Save' })).toBeDisabled();

  // Now saving is offered.
  await page.goto('./#/live/yard');
  await page.getByRole('button', { name: 'PTZ', exact: true }).click();
  const panel = page.getByTestId('ptz-panel');
  await panel.getByRole('button', { name: 'Add preset' }).click();
  // The name is asked in the list, with the next free "Preset N" filled in.
  const add = panel.getByRole('form', { name: 'Add preset' });
  await expect(add.getByLabel('Name', { exact: true })).toHaveValue('Preset 1');
  await add.getByLabel('Name', { exact: true }).fill('Front gate');
  await add.getByRole('button', { name: 'Save' }).click();
  await expect(panel.getByRole('button', { name: /^Front gate/ })).toBeVisible();
  await expect(add).toHaveCount(0);

  // Go to it.
  await panel.getByRole('button', { name: /^Front gate/ }).click();
  await expect
    .poll(async () => (await sent(page)).some((line) => /^POST presets\/.*\/go$/.test(line)))
    .toBe(true);

  // No divider under the last row of the list.
  const lastRow = panel.getByRole('list', { name: 'Presets' }).getByRole('listitem').last();
  await expect(lastRow).toHaveCSS('border-bottom-width', '0px');

  // Rename.
  await panel.getByRole('button', { name: 'Rename Front gate' }).click();
  const rename = page.getByRole('dialog', { name: 'Rename preset' });
  await rename.getByLabel('Name').fill('Back gate');
  await rename.getByRole('button', { name: 'Rename' }).click();
  await expect(panel.getByRole('button', { name: /^Back gate/ })).toBeVisible();

  // Delete asks first.
  await panel.getByRole('button', { name: 'Delete preset Back gate' }).click();
  await page
    .getByRole('dialog', { name: 'Delete preset' })
    .getByRole('button', { name: 'Delete', exact: true })
    .click();
  await expect(panel.getByRole('button', { name: /^Back gate/ })).toHaveCount(0);

  // Home: setting it asks, and a home that something uses lists the uses first.
  await panel.getByRole('button', { name: 'Set the current position as home' }).click();
  await page
    .getByRole('dialog', { name: 'Set home here' })
    .getByRole('button', { name: 'Set home' })
    .click();
  const inUse = page.getByRole('dialog', { name: 'Home is in use' });
  await expect(inUse).toContainText('The camera goes home after 60 seconds');
  await inUse.getByRole('button', { name: 'Replace anyway' }).click();
  await expect(panel.getByRole('status')).toContainText('Home is set here.');
  expect(
    (await sent(page)).filter((line) => line.startsWith('POST home/set')).map((line) => line),
  ).toEqual(['POST home/set', 'POST home/set?force=true']);

  // Go home: the button in the middle of the pad, and the H key while the pad has the focus.
  const home = page.getByRole('button', { name: 'Go to the home position' });
  await expect(home).toHaveAttribute('title', 'Go to the home position');
  await home.click();
  await expect
    .poll(async () => (await sent(page)).filter((line) => line === 'POST home/go').length)
    .toBe(1);
  // While a go home waits for its answer another one is ignored: the camera is on its way there already. The answer has
  // been handled once the page, in the same step, reads the capabilities again.
  await expect
    .poll(async () => {
      const lines = await sent(page);
      return lines.slice(lines.lastIndexOf('POST home/go')).includes('GET capabilities');
    })
    .toBe(true);
  await page.getByRole('application', { name: 'PTZ pad' }).focus();
  await page.keyboard.press('h');
  await expect
    .poll(async () => (await sent(page)).filter((line) => line === 'POST home/go').length)
    .toBe(2);
});

test('a camera that was not tested has no Home button', async ({ page }) => {
  await showPtz(page);
  await expect(page.getByRole('button', { name: 'Go to the home position' })).toHaveCount(0);
});

test('a View only user, without the PTZ permission, has no PTZ controls and asks the camera nothing', async ({
  page,
}) => {
  // ?as=view signs the mocked box in as Ann, View only on every camera.
  await page.goto('./?as=view#/live/yard');
  await expect(page.getByRole('button', { name: 'Full screen' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'PTZ', exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Presets' })).toHaveCount(0);
  expect(await sent(page)).toEqual([]);
});

// ---------- the Presets menu, the docked window, and delete ----------

test('resting the pointer on Presets opens a menu above it, and a click on an item goes to the preset', async ({
  page,
}) => {
  await showPtz(page);
  const button = page.getByRole('button', { name: 'Presets', exact: true });
  const before = await settledBox(button);
  await button.hover();
  const menu = page.getByRole('menu', { name: 'Presets' });
  await expect(menu).toBeVisible();
  await expect(menu.getByRole('menuitem')).toHaveCount(2);
  const at = await settledBox(menu);
  // Above the button, on its left edge, and wholly on the screen.
  expect(at.y + at.height).toBeLessThanOrEqual(before.y + 1);
  expect(Math.abs(at.x - before.x)).toBeLessThanOrEqual(2);
  expect(at.y).toBeGreaterThanOrEqual(0);
  // Nothing covers it: the point in the middle of the menu is the menu's own.
  const hit = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('[role="menu"]') !== null,
    { x: at.x + at.width / 2, y: at.y + at.height / 2 },
  );
  expect(hit).toBe(true);
  await menu.getByRole('menuitem', { name: 'Gate' }).click();
  await expect
    .poll(async () => (await sent(page)).filter((line) => /^POST presets\/.*2.*\/go$/.test(line)))
    .toHaveLength(1);
  await expect(menu).toHaveCount(0);
  // The button itself did not move.
  await expectBoxKept(button, before, 'the Presets button');
});

test('the Presets button is the square icon button Click to move is, its icon on the same centre, and its menu has menu rows', async ({
  page,
}) => {
  await showPtz(page);
  await fontsReady(page);
  const bar = page.getByRole('toolbar', { name: /^Controls of/ });
  const click = bar.getByRole('button', { name: 'Click to move', exact: true });
  const presets = bar.getByRole('button', { name: 'Presets', exact: true });
  const [clickBox, presetsBox] = [await settledBox(click), await settledBox(presets)];
  const [clickIcon, presetsIcon] = [
    await settledBox(click.locator('svg')),
    await settledBox(presets.locator('svg')),
  ];
  expect(presetsBox.width).toBeCloseTo(clickBox.width, 1);
  expect(presetsBox.height).toBeCloseTo(clickBox.height, 1);
  // The icon sits in the middle of its button, as its neighbour's does: on one centre line across the row.
  const centre = (box: Box) => ({ x: box.x + box.width / 2, y: box.y + box.height / 2 });
  expect(Math.abs(centre(presetsIcon).y - centre(clickIcon).y)).toBeLessThanOrEqual(0.5);
  expect(Math.abs(centre(presetsIcon).x - centre(presetsBox).x)).toBeLessThanOrEqual(0.5);
  expect(Math.abs(centre(presetsIcon).y - centre(presetsBox).y)).toBeLessThanOrEqual(0.5);

  await presets.hover();
  const menu = page.getByRole('menu', { name: 'Presets' });
  await expect(menu).toBeVisible();
  const menuBox = await settledBox(menu);
  expect(menuBox.width).toBeGreaterThanOrEqual(192);
  const row = await settledBox(menu.getByRole('menuitem').first());
  expect(row.height).toBeGreaterThanOrEqual(40);
});

test('the presets window is docked on the left and leaves the middle of the picture and the pad free', async ({
  page,
}) => {
  await showPtz(page);
  await fontsReady(page);
  const panel = page.getByTestId('ptz-panel');
  const picture = await settledBox(page.getByRole('group', { name: /^Picture of Yard/ }));
  const at = await settledBox(panel);
  const pad = await settledBox(page.getByRole('application', { name: 'PTZ pad' }));
  const button = await settledBox(page.getByRole('button', { name: 'Presets', exact: true }));
  // Along the left edge of the picture, and short of its middle.
  expect(at.x - picture.x).toBeLessThan(24);
  expect(at.x + at.width).toBeLessThan(picture.x + picture.width / 2 - 100);
  // It does not touch the pad or the Presets button.
  const apart = (a: Box, b: Box) =>
    a.x + a.width <= b.x || b.x + b.width <= a.x || a.y + a.height <= b.y || b.y + b.height <= a.y;
  expect(apart(at, pad)).toBe(true);
  expect(apart(at, button)).toBe(true);
  // As tall as its content, never down into the PTZ controls (patterns/live-timeline.md, The
  // Presets panel): it ends above the overlay, measured.
  const overlay = await settledBox(page.getByTestId('ptz-overlay'));
  expect(at.y + at.height).toBeLessThanOrEqual(overlay.y);
  // The point in the middle of the picture is the picture's: neither the window nor the controls.
  const middle = await page.evaluate(
    ({ x, y }) => {
      const found = document.elementFromPoint(x, y);
      return found?.closest('[data-testid="ptz-panel"], [data-testid="ptz-overlay"]') ?? null;
    },
    { x: picture.x + picture.width / 2, y: picture.y + picture.height / 2 },
  );
  expect(middle).toBeNull();
  // The pad can be reached: the point in its middle is the pad's.
  const onPad = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('[role="application"]') !== null,
    { x: pad.x + pad.width / 2, y: pad.y + pad.height / 2 },
  );
  expect(onPad).toBe(true);

  // Shut, and it stays shut when the page is read again.
  await page.getByRole('button', { name: 'Close presets' }).click();
  await expect(panel).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole('application', { name: 'PTZ pad' })).toBeVisible();
  await expect(panel).toHaveCount(0);
});

test('delete asks first and removes the preset from the window and the menu, on a camera that was not tested', async ({
  page,
}) => {
  await showPtz(page);
  const panel = page.getByTestId('ptz-panel');
  await panel.getByRole('button', { name: 'Delete preset Door' }).click();
  const dialog = page.getByRole('dialog', { name: 'Delete preset' });
  await expect(dialog).toContainText('Delete “Door”?');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(panel.getByRole('button', { name: /^Door/ })).toBeVisible();
  await panel.getByRole('button', { name: 'Delete preset Door' }).click();
  await page
    .getByRole('dialog', { name: 'Delete preset' })
    .getByRole('button', { name: 'Delete', exact: true })
    .click();
  await expect(panel.getByRole('button', { name: /^Door/ })).toHaveCount(0);
  await page.getByRole('button', { name: 'Presets', exact: true }).hover();
  const menu = page.getByRole('menu', { name: 'Presets' });
  await expect(menu.getByRole('menuitem', { name: 'Gate' })).toBeVisible();
  await expect(menu.getByRole('menuitem', { name: 'Door' })).toHaveCount(0);
});

test('a double-click on the picture where the docked window stands does not centre the camera', async ({
  page,
}) => {
  await showPtz(page);
  const picture = await settledBox(page.getByRole('group', { name: /^Picture of Yard/ }));
  const panel = await settledBox(page.getByTestId('ptz-panel'));
  // A point in the window's footprint, over the picture, is the window's, not the picture's.
  const x = panel.x + panel.width / 2;
  const y = panel.y + panel.height / 2;
  expect(x).toBeLessThan(picture.x + picture.width);
  expect(y).toBeLessThan(picture.y + picture.height);
  await page.mouse.dblclick(x, y);
  await page.waitForTimeout(500);
  expect((await sent(page)).some((line) => line.startsWith('POST center'))).toBe(false);
});

// ---------- a phone held upright: the bar's menus stay on the screen (review of PR 260) ----------

test.describe('on a 375 px phone', () => {
  test.use({ viewport: { width: 375, height: 812 } });

  async function expectOnScreen(page: Page, menuName: string) {
    const menu = page.getByRole('menu', { name: menuName });
    await expect(menu).toBeVisible();
    const box = await settledBox(menu);
    expect(box.x).toBeGreaterThanOrEqual(0);
    expect(box.x + box.width).toBeLessThanOrEqual(375);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      375,
    );
  }

  test('the Presets menu stays inside the screen', async ({ page }) => {
    await showPtz(page);
    const presets = page.getByRole('button', { name: 'Presets', exact: true });
    if (!(await presets.isVisible())) {
      await page.locator('button[aria-label="More controls"]:visible').first().click();
    }
    await presets.focus();
    await page.keyboard.press('Enter');
    await expectOnScreen(page, 'Presets');
  });

  test('the playback speed menu stays inside the screen', async ({ page }) => {
    await page.goto(`./#/live/yard?at=${String(Date.now() - 10 * 60_000)}`);
    const speed = page.getByRole('button', { name: /^Playback speed/ });
    await speed.focus();
    await page.keyboard.press('ArrowUp');
    await expectOnScreen(page, 'Playback speed');
  });
});
