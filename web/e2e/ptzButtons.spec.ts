import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { pressPtz } from './layout';

/*
 * The PTZ button pad in a real browser on the mocked box (Task 89), on the desktop and, with a touch screen, on a phone:
 * the pad is chosen in Settings, a tap nudges, a hold moves and a release stops, every target is 44 px or more, and the
 * switches for a camera that goes the wrong way save what was set. The PTZ requests are read from `window.__ptzLog`.
 */

const sent = (page: Page) =>
  page.evaluate(() => (window as unknown as { __ptzLog: string[] }).__ptzLog);

/** Chooses the buttons for every camera in Settings › Cameras, then opens the Yard with its controls shown. */
async function showButtons(page: Page) {
  await page.goto('./#/settings/cameras');
  const card = page.getByRole('region', { name: 'PTZ' });
  const buttons = card.getByRole('radio', { name: 'Buttons' });
  // Clear of the sticky save bar, which is there at rest now (README rule 23).
  await buttons.evaluate((radio) => {
    radio.scrollIntoView({ block: 'center' });
  });
  await buttons.click({ force: true });
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
  await page.goto('./#/live/yard');
  await pressPtz(page.getByRole('toolbar', { name: 'Controls of Yard' }));
  await expect(page.getByRole('group', { name: 'PTZ buttons' })).toBeVisible();
}

test('at 360 px wide the pad fits: no sideways scroll, every button 44 px or more, none over another', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 740 });
  await showButtons(page);
  const names = [
    'Move up',
    'Move down',
    'Move left',
    'Move right',
    'Optical zoom in',
    'Optical zoom out',
  ];
  const boxes = [];
  for (const name of names) {
    const box = await page.getByRole('button', { name, exact: true }).boundingBox();
    if (!box) throw new Error(`${name} has no box`);
    expect(box.width, `${name} width`).toBeGreaterThanOrEqual(43.5);
    expect(box.height, `${name} height`).toBeGreaterThanOrEqual(43.5);
    expect(box.x, `${name} left`).toBeGreaterThanOrEqual(0);
    expect(box.x + box.width, `${name} right`).toBeLessThanOrEqual(360);
    boxes.push({ name, ...box });
  }
  for (const [i, a] of boxes.entries()) {
    for (const b of boxes.slice(i + 1)) {
      const apart =
        a.x + a.width <= b.x + 0.5 ||
        b.x + b.width <= a.x + 0.5 ||
        a.y + a.height <= b.y + 0.5 ||
        b.y + b.height <= a.y + 0.5;
      expect(apart, `${a.name} and ${b.name} overlap`).toBe(true);
    }
  }
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);
});

test('the buttons replace the joystick once chosen; each is 44 px or more and nothing scrolls sideways', async ({
  page,
}) => {
  await showButtons(page);
  await expect(page.getByRole('application', { name: 'PTZ pad' })).toHaveCount(0);
  for (const name of ['Move up', 'Move down', 'Move left', 'Move right']) {
    const box = await page.getByRole('button', { name, exact: true }).boundingBox();
    if (!box) throw new Error(`${name} has no box`);
    expect(box.width, `${name} width`).toBeGreaterThanOrEqual(43.5);
    expect(box.height, `${name} height`).toBeGreaterThanOrEqual(43.5);
  }
  const zoom = await page.getByRole('button', { name: 'Optical zoom in' }).boundingBox();
  expect(zoom?.width ?? 0).toBeGreaterThanOrEqual(43.5);
  const view = page.viewportSize();
  const pad = await page.getByRole('group', { name: 'PTZ buttons' }).boundingBox();
  if (!view || !pad) throw new Error('no boxes');
  expect(pad.x).toBeGreaterThanOrEqual(0);
  expect(pad.x + pad.width).toBeLessThanOrEqual(view.width);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
    view.width,
  );
});

const moves = async (page: Page) =>
  (await sent(page)).filter((line) => line.startsWith('POST move'));
const stops = async (page: Page) =>
  (await sent(page)).filter((line) => line.startsWith('POST stop'));

test('a tap is one move and one Stop, never a step, and a press held moves the camera until it is let go with no Stop before', async ({
  page,
  hasTouch,
}) => {
  await showButtons(page);
  const right = page.getByRole('button', { name: 'Move right', exact: true });

  // A tap: the move as the button goes down, the Stop after it.
  if (hasTouch) await right.tap();
  else await right.click();
  await expect.poll(async () => (await stops(page)).length).toBe(1);
  expect(await moves(page)).toHaveLength(1);
  // A button starts slow (0.4 of the button speed, 0.5): a tap is a small step.
  expect((await moves(page))[0]).toContain('"pan":0.2');
  expect((await sent(page)).some((line) => line.startsWith('POST nudge'))).toBe(false);

  // A hold: the move goes out while the pointer is still down, and is only resent until it comes up.
  const box = await right.boundingBox();
  if (!box) throw new Error('no box');
  const x = box.x + box.width / 2;
  const y = box.y + box.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  // It starts slow, and the first resend (about 300 ms in) carries the button speed.
  await expect.poll(async () => (await moves(page)).length, { timeout: 5000 }).toBeGreaterThan(2);
  const first = (await moves(page))[1] ?? '';
  expect(first).toContain('"pan":0.2');
  expect(first).toContain('"timeoutMs":1000');
  expect((await moves(page))[2]).toContain('"pan":0.5');
  await page.waitForTimeout(1500);
  expect(await stops(page)).toHaveLength(1);
  await page.mouse.up();
  // A let-go Stop says so (the box then keeps a tap's shortest move).
  await expect.poll(async () => (await sent(page)).at(-1)).toMatch(/^POST stop([?]letGo=true)?$/);
  expect(await stops(page)).toHaveLength(2);
});

test('the arrow keys press the buttons while the pad has the focus: a move from the key going down, a Stop when it comes up', async ({
  page,
  hasTouch,
}) => {
  test.skip(hasTouch, 'a phone has no keyboard');
  await showButtons(page);
  await page.getByRole('group', { name: 'PTZ buttons' }).focus();

  await page.keyboard.press('ArrowUp');
  await expect.poll(async () => (await stops(page)).length).toBe(1);
  expect((await moves(page))[0]).toContain('"tilt":0.2');
  expect((await sent(page)).some((line) => line.startsWith('POST nudge'))).toBe(false);

  await page.keyboard.down('ArrowLeft');
  await expect
    .poll(async () => (await sent(page)).filter((line) => line.startsWith('POST move')).length, {
      timeout: 5000,
    })
    .toBeGreaterThanOrEqual(1);
  await page.keyboard.up('ArrowLeft');
  // A let-go Stop says so (the box then keeps a tap's shortest move).
  await expect.poll(async () => (await sent(page)).at(-1)).toMatch(/^POST stop([?]letGo=true)?$/);
});

test('"Controls go the wrong way?" has the three switches and a live test that nudges', async ({
  page,
  hasTouch,
}) => {
  test.skip(hasTouch, 'the presets are in a sheet on a phone; the desktop panel is checked here');
  await page.goto('./#/live/yard');
  await page.getByRole('button', { name: 'PTZ', exact: true }).click();
  const panel = page.getByTestId('ptz-panel');
  await panel.getByRole('button', { name: 'Controls go the wrong way?' }).click();

  await panel.getByRole('switch', { name: 'Swap up/down with left/right' }).click();
  await expect(panel.getByRole('switch', { name: 'Swap up/down with left/right' })).toBeChecked();
  // Saved at once: the switches are on again when it is done, and say nothing (README rule 23).
  await expect(panel.getByRole('switch', { name: 'Invert up and down' })).toBeEnabled();
  await panel.getByRole('switch', { name: 'Invert up and down' }).click();
  await expect(panel.getByRole('switch', { name: 'Invert up and down' })).toBeChecked();
  await expect(panel.getByRole('switch', { name: 'Invert left and right' })).not.toBeChecked();

  await panel.getByRole('button', { name: 'Test: press Up' }).click();
  await expect(panel.getByText(/Did the camera go up\?/)).toBeVisible();
  await expect
    .poll(async () => (await sent(page)).filter((line) => line.startsWith('POST nudge')))
    .toEqual(['POST nudge {"tilt":1}']);

  // Back to the global value.
  await panel
    .getByRole('button', { name: 'Use the global value for Swap up/down with left/right' })
    .click();
  await expect(
    panel.getByRole('switch', { name: 'Swap up/down with left/right' }),
  ).not.toBeChecked();
});
