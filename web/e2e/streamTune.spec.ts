import { expect, test } from './fixtures';

/*
 * Stream tuning (Task 58) against the mocked API: a camera's panel gets a Streams tab with a card
 * per stream, read from the camera. The mocked camera holds a frame rate above 20 fps down to 20
 * without saying so; the read-back shows it.
 */

test('open a camera, change the frame rate, apply, and see what the camera holds', async ({
  page,
}) => {
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  const panel = page.getByRole('complementary', { name: 'Yard' });
  await panel.getByRole('tab', { name: 'Streams' }).click();

  const main = panel.getByRole('region', { name: 'Main stream', exact: true });
  await expect(main.getByRole('combobox', { name: 'Main stream codec' })).toContainText('H.264');
  await expect(main.getByRole('combobox', { name: 'Main stream frame rate' })).toContainText(
    '20 fps',
  );
  const apply = main.getByRole('button', { name: 'Apply' });
  await expect(apply).toBeDisabled();

  await main.getByRole('combobox', { name: 'Main stream frame rate' }).click();
  await page.getByRole('option', { name: '30 fps' }).click();
  await expect(apply).toBeEnabled();
  await apply.click();

  // The camera took 20 fps, not 30: the read-back is shown, the difference said.
  await expect(
    main.getByText('The camera holds 20 fps for the frame rate, not 30 fps.'),
  ).toBeVisible();
  await expect(main.getByRole('combobox', { name: 'Main stream frame rate' })).toContainText(
    '20 fps',
  );
  await expect(apply).toBeDisabled();
});

test('the settings search leads to the camera panel for a stream setting', async ({ page }) => {
  await page.goto('./#/settings/general');
  await page.getByRole('searchbox', { name: 'Search settings' }).fill('frame rate');
  await page.getByRole('link', { name: /Cameras › Frame rate/ }).click();

  await expect(page).toHaveURL(/#\/settings\/cameras$/);
});

test('a stream with G.711 audio is switched to AAC in one click, under its video card', async ({
  page,
}) => {
  await page.goto('./#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Yard' }).click();
  const panel = page.getByRole('complementary', { name: 'Yard' });
  await panel.getByRole('tab', { name: 'Streams' }).click();

  const audio = panel.getByRole('region', { name: 'Main stream audio' });
  const encoding = audio.getByRole('combobox', { name: 'Main stream audio encoding' });
  await expect(encoding).toContainText('G.711');
  await expect(
    audio.getByRole('combobox', { name: 'Main stream audio sample rate' }),
  ).toContainText('8 kHz');
  await audio.getByRole('button', { name: 'Switch to AAC', exact: true }).click();

  await expect(audio.getByText('Applied. The camera holds the new settings.')).toBeVisible();
  await expect(encoding).toContainText('AAC');
  await expect(audio.getByRole('button', { name: 'Switch to AAC', exact: true })).toHaveCount(0);
});
