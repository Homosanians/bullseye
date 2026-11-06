import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Measurement, not a check (run with FIGURES=1; it prints JSON lines): how often the time
 * scroller asks for coverage and events while it is scrolled, how often its skeleton shows on a
 * scroll down and back up, and how far the live edge lags behind now. The mocked box answers
 * coverage in 250 ms and events in 150 ms.
 */

test.skip(!process.env.FIGURES, 'measurement only');
test.setTimeout(240_000);

/** From the default hour: how many presses of which key reach each zoom. */
const ZOOMS: Record<string, { key: '+' | '-'; presses: number }> = {
  '5min': { key: '+', presses: 3 },
  '30min': { key: '+', presses: 1 },
  '1day': { key: '-', presses: 4 },
};

const slider = (page: Page) => page.getByRole('slider', { name: 'Time on the scale' });

async function open(page: Page, zoom: string, extra = '') {
  await page.goto(`./?coverageDelay=250&eventsDelay=150&eventsLog=1${extra}#/live/orchard`);
  await expect(page.getByTestId('track').first()).toBeVisible();
  const scale = slider(page);
  await scale.focus();
  const { key, presses } = ZOOMS[zoom] ?? { key: '+', presses: 0 };
  for (let at = 0; at < presses; at += 1) {
    await page.keyboard.press(key);
    await page.waitForTimeout(400);
  }
  await page.waitForTimeout(1500);
  const box = await scale.boundingBox();
  if (box === null) throw new Error('no scale');
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  // Off the window the first view asked for, at its own zoom, before anything is counted.
  if (zoom !== '1day') {
    for (let at = 0; at < (zoom === '5min' ? 30 : 8); at += 1) await page.mouse.wheel(0, 400);
    await page.waitForTimeout(2500);
  }
}

const counts = (page: Page) =>
  page.evaluate(() => {
    const held = window as unknown as { __coverageLog: string[]; __eventsLog: unknown[] };
    return { coverage: held.__coverageLog.length, events: held.__eventsLog.length };
  });

const skeletonShown = async (page: Page) => (await page.getByTestId('skeleton').count()) > 0;

for (const width of [1280, 360]) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: width === 360 ? 740 : 800 } });

    for (const zoom of Object.keys(ZOOMS)) {
      test(`figures at ${zoom}`, async ({ page }) => {
        await open(page, zoom);
        // Steady scrolling into the past, as a person reads: a wheel step of 150 px, then 700 ms
        // to look, for 30 s.
        const scaleAt = () =>
          Promise.all(
            ['data-top', 'data-span'].map((name) => slider(page).getAttribute(name)),
          ).then(([top, span]) => ({ top: Number(top), span: Number(span) }));
        const viewBefore = await scaleAt();
        const before = await counts(page);
        const started = Date.now();
        while (Date.now() - started < 30_000) {
          await page.mouse.wheel(0, 150);
          await page.waitForTimeout(700);
        }
        const after = await counts(page);
        const viewAfter = await scaleAt();
        const minutes = (Date.now() - started) / 60_000;
        // Down then up: 12 steps of 200 px down, a rest, then 12 back up, the skeleton sampled.
        await page.waitForTimeout(1500);
        let down = 0;
        let up = 0;
        for (let step = 0; step < 12; step += 1) {
          await page.mouse.wheel(0, 200);
          await page.waitForTimeout(300);
          if (await skeletonShown(page)) down += 1;
        }
        await page.waitForTimeout(1500);
        for (let step = 0; step < 12; step += 1) {
          await page.mouse.wheel(0, -200);
          await page.waitForTimeout(300);
          if (await skeletonShown(page)) up += 1;
        }
        console.log(
          JSON.stringify({
            width,
            zoom,
            coveragePerMin: Math.round((after.coverage - before.coverage) / minutes),
            eventsPerMin: Math.round((after.events - before.events) / minutes),
            skeletonStepsDown: `${String(down)}/12`,
            skeletonStepsUp: `${String(up)}/12`,
            spanMin: viewBefore.span / 60_000,
            scrolledMin: Math.round((viewBefore.top - viewAfter.top) / 60_000),
          }),
        );
      });
    }

    for (const where of ['camera', 'grid'] as const) {
      test(`idle requests, ${where}`, async ({ page }) => {
        // Left alone for two minutes in live: what the page asks for while nobody touches it.
        await page.goto(
          where === 'camera'
            ? './?coverageDelay=250&eventsDelay=150&eventsLog=1#/live/orchard'
            : './?coverageDelay=250&eventsDelay=150&eventsLog=1&cameras=10#/live',
        );
        await expect(page.getByTestId('track').first()).toBeVisible();
        await page.waitForTimeout(5000);
        const before = await counts(page);
        await page.waitForTimeout(120_000);
        const after = await counts(page);
        console.log(
          JSON.stringify({
            width,
            idle: where,
            coveragePerMin: Math.round((after.coverage - before.coverage) / 2),
            eventsPerMin: Math.round((after.events - before.events) / 2),
          }),
        );
      });
    }

    test('live edge lag', async ({ page }) => {
      await open(page, '5min', '&growing=1');
      // Moved off live and back, as the owner did: the view moved, then live again.
      await page.mouse.wheel(0, 200);
      await page.waitForTimeout(800);
      await page.keyboard.press('Home');
      const scale = slider(page);
      const lags: number[] = [];
      for (let at = 0; at < 30; at += 1) {
        await page.waitForTimeout(2000);
        const lag = await scale.evaluate((node) => {
          const span = Number(node.getAttribute('data-span'));
          const height = node.getBoundingClientRect().height - 24;
          const bars = [...node.querySelectorAll<HTMLElement>('[data-testid="track"]')];
          if (bars.length === 0) return null;
          const top = Math.min(...bars.map((bar) => parseFloat(bar.style.top || '0')));
          return (Math.max(0, top - 12) * span) / height / 1000;
        });
        if (lag !== null) lags.push(lag);
      }
      console.log(
        JSON.stringify({
          width,
          liveEdgeLagSeconds: {
            max: Math.round(Math.max(...lags)),
            mean: Math.round(lags.reduce((a, b) => a + b, 0) / lags.length),
          },
        }),
      );
    });
  });
}
