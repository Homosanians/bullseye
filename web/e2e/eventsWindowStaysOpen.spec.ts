import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The events window of a mark stays open in live: the live edge ticks, the
 * scale follows now and a new event joins the open fold, and the window stays, listing it. Escape
 * and a press outside it close it. Over the mocked box, with the page's clock run on by hand.
 */

const START = new Date('2026-10-13T12:00:05Z');

const named = (count: number) => (count === 1 ? 'Camera event' : `${String(count)} camera events`);

/**
 * Gate's camera says a tamper (an Alert, so the grid marks it too) a second after `afterMs`: kept
 * by the box and said on the socket, as the server's ingest does, so the grid's Alerts read again
 * from the feed find it.
 */
async function tamperAfter(page: Page, afterMs: number) {
  await page.evaluate((start) => {
    (window as unknown as { __cameraSays: (event: unknown) => boolean }).__cameraSays({
      id: 'e2e-joins-the-fold',
      source: 'onvif_profile_t',
      kind: 'tamper',
      cameraId: 'gate',
      severity: 'warning',
      start: new Date(start).toISOString(),
      end: null,
      message: 'Gate: tamper',
    });
  }, afterMs + 1000);
}

for (const [name, route] of [
  ['the one-camera view', './#/live/gate'],
  ['the grid', './#/live'],
] as const) {
  test(`in ${name} the events window stays open in live and grows with a new event of its fold`, async ({
    page,
  }) => {
    await page.clock.install({ time: START });
    // The grid marks Detections by default (E2); the tamper below is a camera event: All marks it.
    await page.addInitScript(() => {
      window.localStorage.setItem('bullseye.liveTimelineEvents', 'all');
    });
    await page.goto(route);
    const mark = page.getByTestId('event-mark').first();
    await expect(mark).toBeVisible();
    const count = Number((await mark.getAttribute('data-count')) ?? 1);
    await mark.click();
    const dialog = page.getByRole('dialog', { name: named(count) });
    await expect(dialog).toBeVisible();
    const starts = await dialog
      .locator('time')
      .evaluateAll((times) => times.map((time) => Date.parse(time.getAttribute('datetime') ?? '')));

    // A newer event of the same fold, then ten seconds of live: the live edge and now tick.
    await tamperAfter(page, Math.max(...starts));
    for (let second = 0; second < 10; second += 1) await page.clock.runFor(1000);
    const grown = page.getByRole('dialog', { name: named(count + 1) });
    await expect(grown).toBeVisible();
    await expect(grown.getByRole('listitem')).toHaveCount(count + 1);
    await expect(page.locator('[data-event-mark][aria-expanded="true"]')).toHaveCount(1);

    // Escape closes it.
    await page.keyboard.press('Escape');
    await expect(grown).toBeHidden();
    // So does a press outside it.
    await page
      .locator(`[data-event-mark][data-count="${String(count + 1)}"]`)
      .first()
      .click();
    await expect(grown).toBeVisible();
    await page.mouse.click(4, 4);
    await expect(grown).toBeHidden();
  });
}
