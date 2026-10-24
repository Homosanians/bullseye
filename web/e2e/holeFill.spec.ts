import { MOCK_STALL_AGO_MS } from '../src/api/mock';
import { expect, test } from './fixtures';

/*
 * A stall of the camera's main stream is a hole in main's coverage that sub fills (Task 86), on the
 * mocked box: the box has no files to play, so the picture is not seen, but the badge, the
 * choice in the control bar and the address are.
 */

test('playing across a hole of HQ that LQ covers shows the LQ badge there, keeps HQ chosen, and the badge goes after the hole', async ({
  page,
}) => {
  // Four seconds before the hole (it is ten seconds long on the mocked box).
  const holeStart = Date.now() - MOCK_STALL_AGO_MS;
  await page.goto(`./#/live/gate?at=${holeStart - 4000}`);
  const tile = page.locator('figure[data-device="gate"]');
  await expect(tile).toHaveAttribute('data-mode', 'playback');
  await expect(page.getByTestId('track').first()).toBeVisible();
  const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
  await expect(bar.getByRole('radio', { name: /^High quality/ })).toBeChecked();
  await expect(page.getByTestId('fill-badge')).toHaveCount(0);

  // Ten seconds on: inside the hole.
  await bar.getByRole('button', { name: 'Forward 10 seconds' }).click();
  const badge = page.getByTestId('fill-badge');
  await expect(badge).toBeVisible();
  await expect(badge).toHaveText('LQ');
  await expect(badge).toHaveAttribute('aria-label', 'LQ: HQ has no footage here');
  await expect(badge).toHaveAttribute('title', 'LQ: HQ has no footage here');
  await expect(bar.getByRole('radio', { name: /^High quality/ })).toBeChecked();

  // Ten seconds more: past the hole, where HQ has footage again.
  await bar.getByRole('button', { name: 'Forward 10 seconds' }).click();
  await expect(badge).toHaveCount(0);
  await expect(bar.getByRole('radio', { name: /^High quality/ })).toBeChecked();
});
