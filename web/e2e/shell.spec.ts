import { expect, test } from './fixtures';

test('opens on the live grid inside the shell', async ({ page }) => {
  await page.goto('./');

  await expect(page.getByRole('banner')).toContainText('Home');
  await expect(page.getByRole('navigation', { name: 'Main' }).getByRole('link')).toHaveCount(8);
  await expect(page.getByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();
  await expect(page).toHaveTitle('Live – Bullseye');
});

test('the rail navigates between the areas', async ({ page }) => {
  await page.goto('./');
  const rail = page.getByRole('navigation', { name: 'Main' });

  for (const area of ['Events', 'Cases', 'Settings', 'Logs', 'System']) {
    await rail.getByRole('link', { name: area }).click();

    // Events writes the list it opened on into its address (`?show=detections`).
    await expect(page).toHaveURL(new RegExp(`#/${area.toLowerCase()}(\\?show=\\w+)?$`));
    await expect(rail.getByRole('link', { name: area })).toHaveAttribute('aria-current', 'page');
    await expect(rail.locator('[aria-current="page"]')).toHaveCount(1);
    await expect(page.getByText('not built yet')).toHaveCount(0);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(area);
    await expect(page).toHaveTitle(`${area} – Bullseye`);
  }

  // Recordings opens the grid in Playback (no camera was watched), and is the place the rail shows there; Back
  // to live moves it to Live, and a past time picked from Live moves it back.
  await rail.getByRole('link', { name: 'Recordings' }).click();
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  await expect(page.getByRole('slider', { name: 'Time on the scale' })).toBeVisible();
  await expect(rail.getByRole('link', { name: 'Recordings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  await expect(rail.locator('[aria-current="page"]')).toHaveCount(1);
  await page.getByRole('button', { name: 'Back to live' }).click();
  await expect(rail.getByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
  await expect(rail.getByRole('link', { name: 'Recordings' })).not.toHaveAttribute(
    'aria-current',
    'page',
  );
  await page.getByRole('slider', { name: 'Time on the scale' }).focus();
  await page.keyboard.press('ArrowDown');
  await expect(page).toHaveURL(/#\/live\?at=\d+$/);
  await expect(rail.getByRole('link', { name: 'Recordings' })).toHaveAttribute(
    'aria-current',
    'page',
  );
  // The one-camera view in Playback is the Recordings place, and the title says so (93d62d0e).
  await expect(page).toHaveTitle('Recordings – Bullseye');

  await rail.getByRole('link', { name: 'Devices' }).click();
  await expect(page.getByRole('table', { name: 'Devices' })).toBeVisible();
  await expect(page).toHaveTitle('Devices – Bullseye');

  await rail.getByRole('link', { name: 'Live' }).click();
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();
  await expect(rail.getByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
});

test('the rail works from the keyboard, and the browser history follows', async ({ page }) => {
  await page.goto('./');
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();

  // The skip link comes first, then the top bar: the mode, the health indicator, the theme, the Live
  // screen's View options and Full screen (48c2dfcc moved them into the bar), and the account
  // menu last, at the bar's far right end.
  // Armed was removed.
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to content' })).toBeFocused();
  await expect(page.getByRole('switch', { name: 'Armed' })).toHaveCount(0);
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: /^Mode: / })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: /System health/ })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: /^Theme: / })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'View options' })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Full screen' })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Signed in as Admin' })).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Live' })).toBeFocused();
  // Live, Events, Recordings, then Devices.
  await page.keyboard.press('Tab');
  await page.keyboard.press('Tab');
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Devices' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'Devices' })).toBeVisible();

  await page.goBack();
  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Live' })).toHaveAttribute('aria-current', 'page');
});

test('the active rail icon takes the accent colour', async ({ page }) => {
  await page.goto('./#/live');
  const accent = await page.evaluate(() => {
    const probe = document.createElement('span');
    probe.style.color = 'var(--color-accent)';
    document.body.append(probe);
    const colour = getComputedStyle(probe).color;
    probe.remove();
    return colour;
  });

  await expect(page.getByRole('link', { name: 'Live' })).toHaveCSS('color', accent);
  await expect(page.getByRole('link', { name: 'Devices' })).not.toHaveCSS('color', accent);
});

test('an unknown address falls back to the live grid', async ({ page }) => {
  await page.goto('./#/no-such-area');

  await expect(page.getByRole('list', { name: 'Cameras' })).toBeVisible();
});

test('a live-only user has a rail without Recordings, Cases, Settings and Logs, and a typed address is not found', async ({
  page,
}) => {
  await page.goto('./?as=live');
  const rail = page.getByRole('navigation', { name: 'Main' });

  await expect(rail.getByRole('link')).toHaveCount(4);
  for (const hidden of ['Recordings', 'Cases', 'Settings', 'Logs']) {
    await expect(rail.getByRole('link', { name: hidden })).toHaveCount(0);
  }

  await page.goto('./?as=live#/timeline');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Not found');
  await expect(page.getByText('Page not found')).toBeVisible();
  await expect(page).toHaveTitle('Not found – Bullseye');
});

test('a user who must change their password sees only that screen, whatever they open', async ({
  page,
}) => {
  await page.goto('./?mustChange=1#/devices');

  await expect(page.getByRole('heading', { level: 1, name: 'Change your password' })).toBeVisible();
  await expect(page.getByRole('navigation')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Cancel' })).toHaveCount(0);
  await expect(page.getByLabel('Current password')).toBeFocused();
});

test('the public share and invite addresses need no sign-in and show no frame', async ({
  page,
}) => {
  await page.goto('./#/share/example-token');
  await expect(page.getByRole('region', { name: 'Shared case' })).toBeVisible();
  await expect(page.getByRole('navigation')).toHaveCount(0);

  await page.goto('./#/invite/example-token');
  await expect(page.getByRole('region', { name: 'Invitation' })).toBeVisible();
  await expect(page.getByRole('navigation')).toHaveCount(0);
});
