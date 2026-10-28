import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The public page behind a share link, in the built app with the mocked box. Its tokens: `good`
 * opens the demo case, `expired` is refused as no longer valid, `full` as open on every device
 * place it has. The page has no frame and asks for no sign-in.
 */

test('a good link shows the case, its clips and its player, and downloads by a ticket', async ({
  page,
}) => {
  const asked: string[] = [];
  page.on('request', (request) => {
    asked.push(request.url());
  });
  await page.goto('./#/share/good');

  await expect(page.getByRole('heading', { level: 1, name: 'Shed break-in' })).toBeVisible();
  await expect(page.getByText(/^This link works until .+\.$/)).toBeVisible();
  await expect(page.getByRole('banner')).toContainText('Shared case');
  await expect(page.getByRole('list', { name: 'Clips' }).getByRole('listitem')).toHaveCount(3);
  await expect(page.getByLabel(/^Recording of Shed, /)).toBeVisible();
  // The demo box lists the clip's footage but has no files to play.
  await expect(page.getByText('The demo has no recordings to play.')).toBeVisible();
  // No frame: no rail, no top bar's user menu.
  await expect(page.getByRole('navigation')).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Signed in as / })).toHaveCount(0);
  // The token has left the address bar.
  expect(new URL(page.url()).hash).toBe('#/share');

  await page.route('**/api/v1/shared/download?ticket=*', (route) =>
    route.fulfill({
      status: 200,
      headers: { 'Content-Disposition': 'attachment; filename="shed-break-in.zip"' },
      body: 'zip',
    }),
  );
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download all' }).click();
  expect((await download).suggestedFilename()).toBe('shed-break-in.zip');
  expect(asked.some((url) => url.includes('/shared/download?ticket='))).toBe(true);
  expect(asked.filter((url) => url.includes('good'))).toEqual([]);
});

test('an expired link says so', async ({ page }) => {
  await page.goto('./#/share/expired');

  await expect(page.getByText('This link has expired or was withdrawn.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Download all' })).toHaveCount(0);
  await expect(page.getByRole('navigation')).toHaveCount(0);
});

test('a full link says so', async ({ page }) => {
  await page.goto('./#/share/full');

  await expect(
    page.getByText('This link has already been opened on as many devices as it allows.'),
  ).toBeVisible();
});

test('on a phone the clips stack under the player and nothing scrolls sideways', async ({
  page,
}) => {
  await page.setViewportSize({ width: 360, height: 780 });
  await page.goto('./#/share/good');

  const video = page.getByLabel(/^Recording of Shed, /);
  const clips = page.getByRole('list', { name: 'Clips' });
  await expect(video).toBeVisible();
  await expect(clips).toBeVisible();
  const picture = await video.boundingBox();
  const list = await clips.boundingBox();
  expect(picture && list && list.y >= picture.y + picture.height).toBe(true);
  await expectNoSidewaysScroll(page, '#/share');
});
