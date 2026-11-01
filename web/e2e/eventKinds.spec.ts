import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Event kinds switched off per camera (`events.record.<source>.<kind>`), on the mocked server: Gate's
 * Motion is turned off in its settings panel, and from then on a motion the camera says makes no
 * event, so no new mark on its time scroller, while its other kinds still do.
 */

/** How many events the scroller's marks hold: a single mark is one, a fold says its count. */
function markedEvents(page: Page) {
  return page
    .locator('[data-event-mark]')
    .evaluateAll((marks) =>
      marks.reduce((sum, mark) => sum + Number(mark.getAttribute('data-count') ?? 1), 0),
    );
}

/** Moves within the app, as a link does: the mocked server keeps what was saved. */
async function go(page: Page, hash: string) {
  await page.evaluate((target) => {
    window.location.hash = target;
  }, hash);
}

/** Gate says an event, as the server's ingest takes it; true when it was kept. */
function gateSays(page: Page, id: string, source: string, kind: string, minutesAgo: number) {
  return page.evaluate(
    ({ id, source, kind, minutesAgo }) =>
      (window as unknown as { __cameraSays: (event: unknown) => boolean }).__cameraSays({
        id,
        source,
        kind,
        cameraId: 'gate',
        severity: 'info',
        start: new Date(Date.now() - minutesAgo * 60_000).toISOString(),
        end: new Date(Date.now() - minutesAgo * 60_000 + 4_000).toISOString(),
        message: `Gate: ${kind}`,
      }),
    { id, source, kind, minutesAgo },
  );
}

test('turning Motion off for Gate stops its new motion marks and leaves its other kinds', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const motionMarks = page.getByRole('button', { name: /^Motion, Camera,/ });
  await expect(motionMarks.first()).toBeVisible();

  // Recorded as every kind is by default: a new motion is one more event on the marks (it may fold with a neighbour).
  const before = await markedEvents(page);
  expect(await gateSays(page, 'e2e-motion-1', 'onvif_profile_t', 'motion', 4)).toBe(true);
  await expect.poll(() => markedEvents(page)).toBe(before + 1);

  // Motion's Detect off for Gate, in its panel; it follows the global values until then.
  await go(page, '#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Gate' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  const kinds = panel.getByRole('region', { name: 'Events' });
  await expect(kinds.getByText('Alert follows the global setting.')).toBeVisible();
  await expect(
    kinds.getByRole('button', { name: 'Use the global value for Motion: on' }),
  ).toHaveCount(0);
  await kinds.getByRole('checkbox', { name: 'Detect Motion', exact: true }).uncheck();
  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(
    kinds.getByRole('button', { name: 'Use the global value for Motion: on' }),
  ).toBeVisible();

  // A new motion makes no event, so no mark; a person still does.
  await go(page, '#/live/gate');
  await expect(motionMarks.first()).toBeVisible();
  const after = await markedEvents(page);
  expect(after).toBe(before + 1);
  expect(await gateSays(page, 'e2e-motion-2', 'onvif_profile_t', 'motion', 3)).toBe(false);
  expect(await gateSays(page, 'e2e-person-1', 'onvif_profile_m', 'person', 2)).toBe(true);
  // Only the person is new: the motion said in between made nothing.
  await expect.poll(() => markedEvents(page)).toBe(after + 1);
  await expect(page.getByRole('button', { name: /Person/ }).first()).toBeVisible();
});

test('an input signal makes no event until its Detect is ticked on for Gate', async ({ page }) => {
  await page.goto('./#/live/gate');
  await expect(page.getByRole('button', { name: /^Motion, Camera,/ }).first()).toBeVisible();

  // Off by default: the input the camera says is not kept.
  expect(await gateSays(page, 'e2e-input-1', 'onvif_profile_t', 'io_input', 4)).toBe(false);

  await go(page, '#/settings/cameras');
  await page.getByRole('table', { name: 'Cameras' }).getByRole('button', { name: 'Gate' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  const kinds = panel.getByRole('region', { name: 'Events' });
  const input = kinds.getByRole('checkbox', { name: 'Detect Input signal' });
  await expect(input).not.toBeChecked();
  await expect(kinds.getByRole('checkbox', { name: 'Detect Tamper' })).toBeChecked();
  await input.check();
  await panel.getByRole('button', { name: 'Save' }).click();
  await expect(
    kinds.getByRole('button', { name: 'Use the global value for Input signal: off' }),
  ).toBeVisible();

  expect(await gateSays(page, 'e2e-input-2', 'onvif_profile_t', 'io_input', 3)).toBe(true);
});
