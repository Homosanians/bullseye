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
  // Following the global list shows no line of words and no reset on the Alert header.
  await expect(kinds.getByRole('checkbox', { name: 'Detect Motion', exact: true })).toBeVisible();
  await expect(kinds.getByText(/^Alert follows/)).toHaveCount(0);
  await expect(kinds.getByRole('button', { name: /^Use the global value for Alert/ })).toHaveCount(
    0,
  );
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
  // The marks are read again after the page opens: polled, not read once.
  await expect.poll(() => markedEvents(page)).toBe(before + 1);
  const after = before + 1;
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

/*
 * Settings › Events: one table whose header row is Type, Detect, Keep footage and
 * Alert, every group's boxes centred under the same headers, at a desk and on a phone, with no
 * sideways scroll.
 */
for (const [name, size] of [
  ['at a desk', { width: 1280, height: 800 }],
  ['on a phone', { width: 375, height: 812 }],
] as const) {
  test(`the event types table keeps its four columns aligned for every group ${name}`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await page.goto('./#/settings/events');
    const table = page.getByRole('group', { name: 'Event types' });
    await expect(table.getByRole('checkbox', { name: 'Detect Motion', exact: true })).toBeVisible();

    const centre = async (name: string) => {
      const box = await table.getByRole('checkbox', { name, exact: true }).boundingBox();
      return Math.round((box?.x ?? 0) + (box?.width ?? 0) / 2);
    };
    const header = async (label: string) => {
      // The header's cell (its column), found by its word: the headers are words only.
      const word = table.locator(':scope > div').first().getByText(label, { exact: true });
      return word.evaluate((words) => {
        const box = (words.closest('[class*="cell"]') ?? words).getBoundingClientRect();
        return Math.round(box.x + box.width / 2);
      });
    };

    // Detect: a camera's row and Bullseye's line up, under the header.
    const detect = await centre('Detect Motion');
    expect(await centre('Detect Person, Bullseye detections')).toBe(detect);
    expect(Math.abs((await header('Detect')) - detect)).toBeLessThanOrEqual(1);
    // Keep footage: a camera's (shown, set by Alert) and Bullseye's (set here) line up.
    const keep = await centre('Keep footage Tamper');
    expect(await centre('Keep footage Person, Bullseye detections')).toBe(keep);
    expect(Math.abs((await header('Keep')) - keep)).toBeLessThanOrEqual(1);
    // Alert: a camera's box, and Bullseye's "By rule" centred in the same column.
    const alert = await centre('Alert Tamper');
    const zone = await table
      .getByRole('link', { name: 'By rule, Bullseye detections' })
      .boundingBox();
    expect(
      Math.abs(Math.round((zone?.x ?? 0) + (zone?.width ?? 0) / 2) - alert),
    ).toBeLessThanOrEqual(1);
    expect(Math.abs((await header('Alert')) - alert)).toBeLessThanOrEqual(1);
    expect(detect).toBeLessThan(keep);
    expect(keep).toBeLessThan(alert);

    // Nothing scrolls sideways.
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
    ).toBe(true);
  });
}

test("a camera's Events group on a phone keeps its columns aligned inside the panel, with no sideways scroll", async ({
  page,
}) => {
  await page.setViewportSize({ width: 375, height: 812 });
  await page.goto('./#/settings/cameras/gate/settings');
  const panel = page
    .getByRole('dialog', { name: 'Gate' })
    .or(page.getByRole('complementary', { name: 'Gate' }));
  const table = panel
    .getByRole('region', { name: 'Events' })
    .getByRole('group', { name: 'Event types' });
  await expect(table.getByRole('checkbox', { name: 'Detect Motion', exact: true })).toBeVisible();

  const box = async (name: string) =>
    (await table.getByRole('checkbox', { name, exact: true }).boundingBox()) ?? { x: 0, width: 0 };
  const keep = await box('Keep footage Tamper');
  const ours = await box('Keep footage Person, Bullseye detections');
  expect(Math.round(ours.x)).toBe(Math.round(keep.x));
  // The last column stays inside the panel and the screen.
  const alert = await box('Alert Tamper');
  expect(alert.x + alert.width).toBeLessThanOrEqual(375);
  expect(await table.evaluate((element) => element.scrollWidth <= element.clientWidth + 1)).toBe(
    true,
  );
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
});

test("Settings › Events leads each kind's row with its glyph, a group row with none, and no row grows sideways at 360 px", async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 780 });
  await page.goto('./#/settings/events');
  const table = page.getByRole('group', { name: 'Event types' });
  const person = table.getByRole('checkbox', { name: 'Detect Person', exact: true });
  await expect(person).toBeVisible();
  const row = person.locator('xpath=ancestor::*[@data-setting-row][1]');
  await expect(row.locator('[data-kind-icon="person"]')).toBeVisible();
  // The source's group rows have none.
  const fold = table.getByRole('button', { name: 'Fold Camera analytics' });
  expect(await fold.locator('xpath=..').locator('[data-kind-icon]').count()).toBe(0);
  // No row is wider than the table, nor the table than the screen.
  const wide = await table
    .locator('[data-setting-row]')
    .evaluateAll((rows) => rows.filter((one) => one.scrollWidth > one.clientWidth + 1).length);
  expect(wide).toBe(0);
  expect(await table.evaluate((element) => element.scrollWidth <= element.clientWidth + 1)).toBe(
    true,
  );
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(
    true,
  );
});

/** The pictogram each kind is drawn with (`web/src/events/eventKinds.ts`). */
const KIND_ICON: Readonly<Record<string, string>> = {
  motion: 'motion',
  tamper: 'tamper',
  audio_alarm: 'sound',
  io_input: 'input',
  person: 'person',
  vehicle: 'vehicle',
  animal: 'animal',
  face: 'face',
  plate: 'plate',
  line_cross: 'lineCross',
  intrusion: 'intrusion',
};

test("a mark and its dialog's Kind row show the kind's pictogram", async ({ page }) => {
  await page.goto('./#/live/gate');
  const single = page.locator('[data-event-mark][data-kind]');
  await expect(single.first()).toBeVisible();
  // Every single mark draws its kind's own pictogram, never the neutral dot of an unknown kind.
  const pairs = await single.evaluateAll((marks) =>
    marks.map((mark) => [
      mark.getAttribute('data-kind') ?? '',
      mark.querySelector('[data-kind-icon]')?.getAttribute('data-kind-icon') ?? '',
    ]),
  );
  expect(pairs.length).toBeGreaterThan(0);
  for (const [kind = '', icon] of pairs) expect(icon, kind).toBe(KIND_ICON[kind]);

  // Its dialog names the kind with the same pictogram.
  const mark = single.first();
  const kind = (await mark.getAttribute('data-kind')) ?? '';
  await mark.click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  await expect(dialog.locator('dt:text-is("Kind") + dd [data-kind-icon]').first()).toHaveAttribute(
    'data-kind-icon',
    KIND_ICON[kind] ?? '',
  );
});
