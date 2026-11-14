import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Follow on Live (1k Task 10), in a real browser on the mocked box started with autotrack on (`?autotrack=on`). The mocked
 * Yard has a person standing in the middle of its picture: a click there follows them, anywhere else is nothing there.
 * The box's own ends (a lost target, someone else taking the camera) are said by `window.__mockFollowEnd`, and another
 * viewer's follow on the events socket by `window.__emitAutotrack` (main.tsx).
 */

const sent = (page: Page) =>
  page.evaluate(() => (window as unknown as { __ptzLog: string[] }).__ptzLog);

async function followMode(page: Page) {
  await page.goto('./?autotrack=on#/live/yard');
  const ptz = page.getByRole('button', { name: 'PTZ', exact: true });
  await expect(page.getByRole('button', { name: 'Full screen' })).toBeVisible();
  if ((await ptz.getAttribute('aria-pressed')) !== 'true') await ptz.click();
  await expect(page.getByRole('application', { name: 'PTZ pad' })).toBeVisible();
  const follow = page.getByRole('button', { name: 'Follow', exact: true });
  await follow.click();
  await expect(follow).toHaveAttribute('aria-pressed', 'true');
  return follow;
}

/** A click of Yard's picture at a point of it (0 to 1 from its top left). */
async function clickAt(page: Page, at: { x: number; y: number }) {
  const picture = page.getByRole('group', { name: /^Picture of Yard/ });
  const box = await picture.boundingBox();
  if (!box) throw new Error('the picture has no box');
  await picture.click({ position: { x: box.width * at.x, y: box.height * at.y } });
}

const endFollow = (page: Page, reason: string, by?: string) =>
  page.evaluate(
    ([why, who]) =>
      (
        window as unknown as { __mockFollowEnd: (id: string, r: string, b?: string) => boolean }
      ).__mockFollowEnd('yard', why, who),
    [reason, by] as const,
  );

test('Follow turns Click to move off; a click on the person follows them with a bracket, and Stop ends it', async ({
  page,
}) => {
  await followMode(page);
  const move = page.getByRole('button', { name: 'Click to move' });
  await expect(move).toHaveAttribute('aria-pressed', 'false');

  await clickAt(page, { x: 0.5, y: 0.5 });

  await expect.poll(async () => (await sent(page)).at(-1)).toMatch(/^POST follow \{"x":0\.5/);
  const bracket = page.getByTestId('follow-bracket');
  await expect(bracket).toBeVisible();
  await expect(bracket).toHaveAttribute('data-matched', '');
  // The bracket sits on the person: in the middle third of the picture across.
  const picture = await page.getByRole('group', { name: /^Picture of Yard/ }).boundingBox();
  const around = await bracket.boundingBox();
  if (!picture || !around) throw new Error('no boxes');
  expect(around.x + around.width / 2).toBeGreaterThan(picture.x + picture.width / 3);
  expect(around.x + around.width / 2).toBeLessThan(picture.x + (picture.width * 2) / 3);
  await expect(page.getByTestId('follow-badge')).toHaveText('Following');

  await page.getByRole('button', { name: 'Stop', exact: true }).click();
  await expect(bracket).toHaveCount(0);
  await expect(page.getByTestId('follow-badge')).toHaveCount(0);
  expect((await sent(page)).at(-1)).toBe('POST follow/stop');
});

test('nothing there shows the plain reason and keeps Follow on', async ({ page }) => {
  const follow = await followMode(page);

  await clickAt(page, { x: 0.85, y: 0.3 });

  await expect(page.getByText('Nothing to follow there')).toBeVisible();
  await expect(follow).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByTestId('follow-bracket')).toHaveCount(0);
});

test('a take-over says who took control, once, and a lost end says the camera is going back', async ({
  page,
}) => {
  await followMode(page);
  await clickAt(page, { x: 0.5, y: 0.5 });
  await expect(page.getByTestId('follow-bracket')).toBeVisible();

  expect(await endFollow(page, 'taken_over', 'Anna')).toBe(true);
  const said = page.getByTestId('follow-end');
  await expect(said).toHaveText('Anna took control');
  await expect(page.getByRole('button', { name: 'Stop', exact: true })).toHaveCount(0);
  // Said once: it goes by itself.
  await expect(said).toHaveCount(0, { timeout: 10_000 });

  await clickAt(page, { x: 0.5, y: 0.5 });
  await expect(page.getByTestId('follow-bracket')).toBeVisible();
  await endFollow(page, 'lost');
  await expect(page.getByTestId('follow-end')).toHaveText('Lost the person; going back');
});

test('another viewer’s follow shows the Following badge on the camera’s tile in the grid', async ({
  page,
}) => {
  await page.goto('./#/live');
  const yard = page.locator('figure[data-device="yard"]');
  await expect(yard).toBeVisible();
  await expect(yard.getByTestId('follow-badge')).toHaveCount(0);

  const at = Date.now();
  const say = (state: 'started' | 'ended', ms: number) =>
    page.evaluate(
      ([what, when]) => {
        (window as unknown as { __emitAutotrack: (change: unknown) => void }).__emitAutotrack({
          cameraId: 'yard',
          state: what,
          trackId: 'track-9',
          label: 'person',
          startedBy: 'filter',
          ...(what === 'ended' ? { reason: 'lost' } : {}),
          at: new Date(when).toISOString(),
        });
      },
      [state, ms] as const,
    );
  // The grid's events socket may still be opening: say it until it is heard.
  await expect
    .poll(async () => {
      await say('started', at);
      return yard.getByTestId('follow-badge').count();
    })
    .toBe(1);
  await expect(yard.getByTestId('follow-badge')).toHaveText('Following');
  await expect(page.getByRole('button', { name: 'Stop', exact: true })).toHaveCount(0);

  await say('ended', at + 1000);
  await expect(yard.getByTestId('follow-badge')).toHaveCount(0);
});
