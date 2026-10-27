import { expect, test } from './fixtures';

/*
 * With "Dim the picture while catching up" off (the default), no layer of a tile that is not
 * live is dimmed, right after a page load: the computed filter and opacity are measured.
 */

test('no layer of a tile that is not live is dimmed by default', async ({ page }) => {
  await page.goto('./#/live');
  await expect(page.getByRole('button', { name: 'Show Gate large' })).toBeVisible();
  const tiles = page.locator('figure[data-device]:not([data-state="playing"])');
  await expect(tiles.first()).toBeVisible();
  await expect(tiles.first()).toHaveAttribute('data-dim', 'off');

  const layers = await page.evaluate(() => {
    const seen: { state: string | null; filter: string; opacity: string }[] = [];
    for (const tile of document.querySelectorAll<HTMLElement>(
      'figure[data-device]:not([data-state="playing"])',
    )) {
      for (const layer of tile.querySelectorAll<HTMLElement>('video, canvas')) {
        const style = getComputedStyle(layer);
        seen.push({
          state: tile.getAttribute('data-state'),
          filter: style.filter,
          opacity: style.opacity,
        });
      }
    }
    return seen;
  });
  expect(layers.length).toBeGreaterThan(0);
  for (const layer of layers) {
    expect(layer.filter).toBe('none');
  }
});
