import { expect, test } from './fixtures';

const playback = (page: import('@playwright/test').Page) =>
  page.getByRole('status', { name: 'Playback' });

test('the timeline of a camera shows its footage and takes a click', async ({ page }) => {
  await page.goto('./#/timeline/gate');

  const bar = page.getByRole('slider', { name: 'Recordings of Gate' });
  await expect(bar.getByTestId('coverage')).toHaveCount(2);
  await bar.click({ position: { x: 200, y: 10 } });
  // The mocked API has no video files; the page says what it could not do, and nothing errors.
  await expect(playback(page)).not.toHaveText('Click the timeline to play a recording.');
});

test('a click on footage tries to play it, and the demo says it has none', async ({ page }) => {
  await page.goto('./#/timeline/gate');
  const bar = page.getByRole('slider', { name: 'Recordings of Gate' });
  await expect(bar.getByTestId('coverage')).toHaveCount(2);

  // Three hours ago, an eighth of the day from the right end.
  const box = await bar.boundingBox();
  if (!box) throw new Error('the bar has no box');
  await bar.click({ position: { x: box.width * (21 / 24), y: box.height / 2 } });
  await expect(playback(page)).toHaveText('The demo has no recordings to play.');
  await expect(page.getByRole('button', { name: 'Go live' })).toBeVisible();

  await page.getByRole('button', { name: 'Go live' }).click();
  await expect(page.getByRole('figure', { name: 'Gate' })).toBeVisible();
});

test('a click before the oldest footage says so, and the drop of the slow disk is marked', async ({
  page,
}) => {
  await page.goto('./#/timeline/gate');
  const bar = page.getByRole('slider', { name: 'Recordings of Gate' });
  await expect(bar.getByTestId('coverage')).toHaveCount(2);

  await bar.click({ position: { x: 20, y: 30 } });
  await expect(playback(page)).toContainText('No footage is kept from before');
  await expect(page.getByRole('button', { name: /^Play from / })).toBeVisible();

  await page.getByRole('radio', { name: 'High quality' }).check({ force: true });
  await expect(bar.getByTestId('drop')).toHaveCount(1);
  await expect(bar.getByTestId('drop')).toHaveAttribute('title', /disk was too slow/);
});

test('the playhead moves from the keyboard and the view zooms', async ({ page }) => {
  await page.goto('./#/timeline/gate');
  const bar = page.getByRole('slider', { name: 'Recordings of Gate' });
  await expect(bar.getByTestId('coverage')).toHaveCount(2);

  await bar.focus();
  await page.keyboard.press('Home');
  const start = Number(await bar.getAttribute('aria-valuenow'));
  await page.keyboard.press('PageUp');
  await expect(bar).toHaveAttribute('aria-valuenow', String(start + 600_000));
  await expect(bar).toHaveAttribute('aria-valuetext', /, not recorded$/);

  const span = async () =>
    Number(await bar.getAttribute('aria-valuemax')) -
    Number(await bar.getAttribute('aria-valuemin'));
  const before = await span();
  await page.keyboard.press('+');
  await expect.poll(span).toBe(before / 2);
  await page.getByRole('button', { name: 'Zoom out' }).click();
  await expect.poll(span).toBe(before);
});

test('the name of a live tile opens its camera view', async ({ page }) => {
  await page.goto('./#/live');

  await page.getByRole('link', { name: 'Yard' }).click();
  await expect(page).toHaveURL(/#\/timeline\/yard$/);
  await expect(page.getByRole('combobox', { name: 'Camera' })).toHaveValue('yard');
});
