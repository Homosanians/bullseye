import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The event pictures beside the time scale: each picture
 * is level with its mark, so its line runs straight across; nothing lies over a picture; and a pan
 * only moves the pictures, which come and go at the strip's edge like a list's items. On a phone
 * held upright (375 x 812) and on a desktop, over the mocked box (Gate: its events and the short
 * "Server restarting" band two hours ago).
 */

const MINUTE = 60_000;

interface Seen {
  name: string;
  hidden: string | null;
  top: number;
  bottom: number;
  middle: number;
  line: { y1: number; y2: number; x1: number; x2: number };
}

/** Every picture of the strip: its name, its "+N", its box down the page, and its line's ends. */
async function pictures(
  page: Page,
): Promise<{ strip: { top: number; bottom: number }; seen: Seen[] }> {
  return page.getByRole('group', { name: 'Event pictures' }).evaluate((strip) => {
    const own = strip.getBoundingClientRect();
    const thumbs = [...strip.querySelectorAll<HTMLElement>('[data-testid="event-thumb"]')];
    const lines = [...strip.querySelectorAll<SVGSVGElement>('[data-testid="event-connector"]')];
    const at = (value: string | null, from: number, size: number) =>
      from +
      (value?.endsWith('%') === true
        ? (Number.parseFloat(value) / 100) * size
        : Number.parseFloat(value ?? '0'));
    return {
      strip: { top: own.top, bottom: own.bottom },
      seen: thumbs.map((thumb, index) => {
        const rect = thumb.getBoundingClientRect();
        const svg = lines[index];
        const box = svg?.getBoundingClientRect();
        const line = svg?.querySelector('line');
        return {
          name: thumb.getAttribute('aria-label') ?? '',
          hidden: thumb.getAttribute('data-hidden'),
          top: rect.top,
          bottom: rect.bottom,
          middle: rect.top + rect.height / 2,
          line:
            box && line
              ? {
                  x1: at(line.getAttribute('x1'), box.left, box.width),
                  y1: at(line.getAttribute('y1'), box.top, box.height),
                  x2: at(line.getAttribute('x2'), box.left, box.width),
                  y2: at(line.getAttribute('y2'), box.top, box.height),
                }
              : { x1: Number.NaN, y1: Number.NaN, x2: Number.NaN, y2: Number.NaN },
        };
      }),
    };
  });
}

/**
 * The points of each picture's part in the strip (its corners and the middles of its edges, 2 px
 * in; on a phone's card the picture alone, not the words beside it, which a gap's chip may cover)
 * where something other than the picture is the topmost thing, with everything taking a press
 * for the moment so that words and lines that take none are found too.
 */
async function coveredPoints(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const style = document.createElement('style');
    style.textContent = '* { pointer-events: auto !important; }';
    document.head.append(style);
    const strip = document.querySelector('[data-testid="event-strip"]');
    if (!strip) throw new Error('no strip');
    const edge = strip.getBoundingClientRect();
    const found: string[] = [];
    for (const thumb of strip.querySelectorAll<HTMLElement>('[data-testid="event-thumb"]')) {
      const image = thumb.querySelector('img') ?? thumb;
      const rect = image.getBoundingClientRect();
      const top = Math.max(rect.top, edge.top) + 2;
      const bottom = Math.min(rect.bottom, edge.bottom) - 2;
      if (bottom <= top) continue;
      const left = rect.left + 2;
      const right = rect.right - 2;
      const xs = [left, (left + right) / 2, right];
      const ys = [top, (top + bottom) / 2, bottom];
      for (const x of xs)
        for (const y of ys) {
          const hit = document.elementFromPoint(x, y);
          if (hit === null || !thumb.contains(hit))
            found.push(
              `${thumb.getAttribute('aria-label') ?? ''} at ${String(Math.round(x))},${String(Math.round(y))}: ${hit?.getAttribute('data-testid') ?? hit?.className.toString() ?? 'nothing'}`,
            );
        }
    }
    style.remove();
    return found;
  });
}

/** The strip's pictures once they have stopped moving (the wheel glides). */
async function settled(page: Page) {
  let last = '';
  let now = await pictures(page);
  await expect
    .poll(async () => {
      last = JSON.stringify(now.seen.map((one) => [one.name, Math.round(one.middle)]));
      now = await pictures(page);
      return JSON.stringify(now.seen.map((one) => [one.name, Math.round(one.middle)])) === last;
    })
    .toBe(true);
  return now;
}

for (const [label, size] of [
  ['a phone held upright', { width: 375, height: 812 }],
  ['a desktop', { width: 1280, height: 800 }],
] as const) {
  test.describe(`on ${label}`, () => {
    test.use({ viewport: size });

    test('every line runs straight across from its mark to the middle of its picture', async ({
      page,
    }) => {
      await page.goto(`./#/live/gate?at=${String(Date.now() - 115 * MINUTE)}`);
      const strip = page.getByRole('group', { name: 'Event pictures' });
      await expect(strip.getByTestId('event-thumb').first()).toBeVisible();
      const { seen } = await settled(page);
      expect(seen.length).toBeGreaterThan(0);
      const markMiddles = await page.getByTestId('event-mark').evaluateAll((all) =>
        all.map((mark) => {
          const rect = mark.getBoundingClientRect();
          return rect.top + rect.height / 2;
        }),
      );
      for (const one of seen) {
        // Level: both ends of the line at one height, the picture's middle.
        expect(Math.abs(one.line.y1 - one.line.y2), one.name).toBeLessThanOrEqual(1);
        expect(Math.abs(one.line.y1 - one.middle), one.name).toBeLessThanOrEqual(1);
        expect(one.line.x2).toBeGreaterThan(one.line.x1);
      }
      // A picture in full view is level with a mark on the scale.
      for (const one of seen.filter((item) => item.top >= 0 && item.bottom <= size.height))
        expect(
          markMiddles.some((middle) => Math.abs(middle - one.middle) <= 2),
          one.name,
        ).toBe(true);
    });

    test('nothing lies over a picture: no band, no band’s words, no other picture, no pill', async ({
      page,
    }) => {
      await page.goto(`./#/live/gate?at=${String(Date.now() - 115 * MINUTE)}`);
      await expect(
        page.getByTestId('offline-band-label').filter({ hasText: 'Server restarting' }),
      ).toBeVisible();
      await expect(page.getByTestId('event-thumb').first()).toBeVisible();
      await settled(page);
      expect(await coveredPoints(page)).toEqual([]);
      // Scrolled a little each way, still nothing over a picture.
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      const box = await scale.boundingBox();
      if (box === null) throw new Error('no scale');
      for (const delta of [60, 60, -200]) {
        await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
        await page.mouse.wheel(0, delta);
        await settled(page);
        // The pointer leaves: a gap's words that slid under it tell what happened, in a tip of theirs.
        await page.mouse.move(1, 1);
        await expect.poll(() => coveredPoints(page)).toEqual([]);
      }
    });

    test('a pan by small steps only moves the pictures: they come and go at the strip’s edge, each keeping its “+N”', async ({
      page,
    }) => {
      await page.goto(`./#/live/gate?at=${String(Date.now() - 100 * MINUTE)}`);
      await expect(page.getByTestId('event-thumb').first()).toBeVisible();
      const scale = page.getByRole('slider', { name: 'Time on the scale' });
      const box = await scale.boundingBox();
      if (box === null) throw new Error('no scale');
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
      let before = await settled(page);
      for (let step = 0; step < 12; step += 1) {
        await page.mouse.wheel(0, step < 6 ? 40 : -40);
        const after = await settled(page);
        const was = new Map(before.seen.map((one) => [one.name, one]));
        const is = new Map(after.seen.map((one) => [one.name, one]));
        // At the strip's edge: its box reaches the strip's top or foot (a pixel's room).
        const atEdge = (one: Seen, strip: { top: number; bottom: number }) =>
          one.top <= strip.top + 1 || one.bottom >= strip.bottom - 1;
        for (const [name, one] of is) {
          const old = was.get(name);
          if (old) expect(one.hidden, name).toBe(old.hidden);
          else
            expect(
              atEdge(one, after.strip) || atEdge(one, before.strip),
              `${name} came in mid-strip`,
            ).toBe(true);
        }
        for (const [name, old] of was) {
          if (!is.has(name))
            expect(
              atEdge(old, before.strip) || atEdge(old, after.strip),
              `${name} went mid-strip`,
            ).toBe(true);
        }
        before = after;
      }
    });
  });
}
