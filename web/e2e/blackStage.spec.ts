import type { Locator } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The video stage is black in both themes. On the mocked box no
 * camera has a picture, so every tile shows its own fill. A colour is checked as the eye sees
 * it: the element's background laid over its ancestors' down to the first opaque one, so a
 * translucent bar over a light page is caught.
 */

type Rgb = [number, number, number];

/** The colour the element's box shows, its translucent backgrounds composed over what is beneath. */
function seen(element: Locator): Promise<{ background: Rgb; text: Rgb }> {
  return element.evaluate((start) => {
    const parse = (value: string): [number, number, number, number] => {
      const numbers = (value.match(/[\d.]+/g) ?? []).map(Number);
      if (value.startsWith('color(')) {
        const [r = 0, g = 0, b = 0, a = 1] = numbers;
        return [r * 255, g * 255, b * 255, a];
      }
      const [r = 0, g = 0, b = 0, a = 1] = numbers;
      return [r, g, b, value.startsWith('rgba') ? a : 1];
    };
    const layers: [number, number, number, number][] = [];
    for (let node: Element | null = start; node; node = node.parentElement) {
      const layer = parse(getComputedStyle(node).backgroundColor);
      if (layer[3] === 0) continue;
      layers.push(layer);
      if (layer[3] >= 1) break;
    }
    let colour: [number, number, number] = [255, 255, 255];
    for (const [r, g, b, a] of layers.reverse())
      colour = [
        r * a + colour[0] * (1 - a),
        g * a + colour[1] * (1 - a),
        b * a + colour[2] * (1 - a),
      ];
    const [tr, tg, tb] = parse(getComputedStyle(start).color);
    return { background: colour, text: [tr, tg, tb] as [number, number, number] };
  });
}

function luminance([r, g, b]: Rgb): number {
  const channel = (c: number) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
}

function contrast(a: Rgb, b: Rgb): number {
  const hi = Math.max(luminance(a), luminance(b));
  const lo = Math.min(luminance(a), luminance(b));
  return (hi + 0.05) / (lo + 0.05);
}

/** Black or near-black: no channel above 24 of 255 (the dark theme's grey is 43). */
function expectNearBlack(colour: Rgb, what: string) {
  expect(
    Math.max(...colour),
    `${what}: rgb(${colour.map(Math.round).join(', ')})`,
  ).toBeLessThanOrEqual(24);
}

for (const scheme of ['light', 'dark'] as const) {
  test(`in the ${scheme} theme the one-camera view's picture area and bar are black, with readable text`, async ({
    page,
  }) => {
    await page.emulateMedia({ colorScheme: scheme });
    await page.goto('./#/live/gate');
    const bar = page.getByRole('toolbar', { name: 'Controls of Gate' });
    await expect(bar).toBeVisible();
    const stage = page.locator('figure[data-state]').filter({ has: bar });

    const area = await seen(stage);
    expectNearBlack(area.background, 'the empty picture area');
    const shown = await seen(bar);
    expectNearBlack(shown.background, 'the bar');
    expect(contrast(shown.text, shown.background)).toBeGreaterThanOrEqual(4.5);
  });

  test(`in the ${scheme} theme a Live tile with no picture is black`, async ({ page }) => {
    await page.emulateMedia({ colorScheme: scheme });
    await page.goto('./');
    const tile = page.getByRole('list', { name: 'Cameras' }).getByRole('figure', { name: 'Yard' });
    await expect(tile).toBeVisible();

    expectNearBlack((await seen(tile)).background, 'the tile');
  });
}
