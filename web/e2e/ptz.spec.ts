import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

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
  await page.getByRole('button', { name: 'PTZ', exact: true }).click();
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
  await expect.poll(async () => (await sent(page)).at(-1)).toBe('POST stop');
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
  await expect.poll(async () => (await sent(page)).at(-1)).toBe('POST stop');
});

test('going to a preset says where the camera is', async ({ page }) => {
  await showPtz(page);
  const panel = page.getByTestId('ptz-panel');
  await panel.getByRole('button', { name: /^Door/ }).click();
  await expect(panel.getByRole('status')).not.toBeEmpty();
  await expect
    .poll(async () => (await sent(page)).some((line) => /^POST presets\/.*\/go$/.test(line)))
    .toBe(true);
});

test('a double-click on the picture centres the camera instead of zooming it', async ({ page }) => {
  await showPtz(page);
  await page
    .getByRole('group', { name: /^Picture of Yard/ })
    .dblclick({ position: { x: 300, y: 120 } });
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
  const camera = page.getByRole('complementary', { name: 'Yard' });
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
  await expect(camera.getByText(/Saved for this camera/)).toBeVisible();

  // Now saving is offered.
  await page.goto('./#/live/yard');
  await page.getByRole('button', { name: 'PTZ', exact: true }).click();
  const panel = page.getByTestId('ptz-panel');
  await panel.getByRole('button', { name: 'Add preset' }).click();
  // The name is asked in the list, with the next free "Preset N" filled in.
  const add = panel.getByRole('form', { name: 'Add preset' });
  await expect(add.getByLabel('Preset name')).toHaveValue('Preset 1');
  await add.getByLabel('Preset name').fill('Front gate');
  await add.getByRole('button', { name: 'Save' }).click();
  await expect(panel.getByRole('button', { name: /^Front gate/ })).toBeVisible();
  await expect(add).toHaveCount(0);

  // Go to it.
  await panel.getByRole('button', { name: /^Front gate/ }).click();
  await expect(panel.getByRole('status')).not.toBeEmpty();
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
