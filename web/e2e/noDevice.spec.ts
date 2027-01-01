import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * Notify me is on and no device of mine is set up: each place says so and leads to the place that
 * sets one up. The demo server starts with no device. At a phone's width, a tablet's and a wide one.
 */

const WORDS = 'None of your devices gets notifications.';
const WIDTHS = [
  [375, 812],
  [768, 1024],
  [1440, 900],
] as const;

/** The block is in the window, whole, and the heading over it too. */
async function expectLanded(page: Page) {
  const device = page.getByRole('region', { name: 'This device' });
  const heading = device.getByRole('heading', { name: 'This device' });
  const push = device.getByRole('region', { name: 'Notifications' });
  await expect(heading).toBeFocused();
  await expect(heading).toBeInViewport({ ratio: 1 });
  await expect(push).toBeInViewport({ ratio: 1 });
  return push;
}

/** A browser that was not asked yet: Playwright's own says "denied" to every page. */
const notAskedYet = () => {
  Object.defineProperty(Notification, 'permission', { get: () => 'default' });
};

for (const [width, height] of WIDTHS) {
  test(`at ${String(width)} px the line on a list's card leads onto This device, in view`, async ({
    page,
  }) => {
    await page.addInitScript(notAskedYet);
    await page.setViewportSize({ width, height });
    await page.goto('./?modules=faces,plates#/plates/lists');
    // A new list notifies who makes it.
    await page.getByRole('button', { name: 'New list' }).click();
    const making = page.getByRole('dialog', { name: 'New list' });
    await making.getByRole('textbox').fill('Deliveries');
    await making.getByRole('button', { name: 'Create' }).click();
    const card = page.getByRole('region', { name: 'Deliveries' });
    await expect(card.getByRole('switch', { name: 'Notify me' })).toBeChecked();
    await expect(card.getByText(WORDS)).toBeVisible();

    await card.getByRole('link', { name: 'Set up a device' }).click();

    const push = await expectLanded(page);
    await expect(push.getByRole('button', { name: 'Turn on push on this device' })).toBeVisible();
    // The cards above it are read after: it is still there once they stand.
    await expect(
      page.getByRole('region', { name: 'Account' }).getByRole('switch', { name: 'Quiet hours' }),
    ).toBeAttached();
    await expectLanded(page);
  });

  test(`at ${String(width)} px a browser that cannot have push reads why where the line leads`, async ({
    page,
  }) => {
    await page.addInitScript(() => {
      Object.defineProperty(window, 'isSecureContext', { get: () => false });
    });
    await page.setViewportSize({ width, height });
    await page.goto('./#/preferences/device');
    const push = await expectLanded(page);
    await expect(push.getByText('Push needs the secure address')).toBeInViewport({ ratio: 1 });
    await expect(push.getByText(/browsers allow push only over HTTPS/)).toBeInViewport({
      ratio: 1,
    });
  });
}

for (const [width, height] of WIDTHS) {
  test(`at ${String(width)} px a new filter is kept on the way from its line to This device`, async ({
    page,
  }) => {
    await page.addInitScript(notAskedYet);
    await page.setViewportSize({ width, height });
    await page.goto('./#/events?newFilter=notify');
    const editor = page.getByRole('region', { name: 'New filter: conditions' });
    await editor.getByRole('textbox', { name: 'Name' }).fill('Back gate');
    await editor.getByRole('link', { name: 'Set up a device' }).click();

    const asks = page.getByRole('dialog', { name: 'Leave the filter?' });
    for (const name of ['Keep editing', 'Discard changes', 'Save and continue'])
      await expect(asks.getByRole('button', { name })).toBeInViewport({ ratio: 1 });
    await asks.getByRole('button', { name: 'Save and continue' }).click();

    await expectLanded(page);
    // The list read again after the save does not take the page back.
    await page.waitForTimeout(500);
    await expectLanded(page);
    // Without a reload, every list of filters has it.
    await page.evaluate(() => {
      window.location.hash = '#/events/notifications';
    });
    await expect(page.getByRole('button', { name: /^Back gate/ })).toBeVisible();
    await page.evaluate(() => {
      window.location.hash = '#/events';
    });
    if (width < 1230) await page.getByRole('button', { name: /^Saved filter/ }).click();
    await expect(page.getByText('Back gate', { exact: true }).first()).toBeVisible();
  });
}

/** A phone of mine is set up: the demo starts with no device. */
const withPhone = () => {
  // eslint-disable-next-line @typescript-eslint/unbound-method -- called on its response below
  const read = Response.prototype.json;
  Response.prototype.json = async function (this: Response) {
    const answer = (await read.call(this)) as { items?: unknown[] } | null;
    // The demo's answers do not say what was asked: an empty list stands for my devices.
    if (answer?.items?.length !== 0) return answer;
    const made = new Date().toISOString();
    return {
      items: [{ id: 'phone', label: 'Phone', created: made, lastSuccess: null, failures: 0 }],
    };
  };
};

/** How far what stands under the line's empty region moves up once the region is taken away. */
const roomOf = (region: Locator) =>
  region.evaluate((empty) => {
    const under = empty.nextElementSibling;
    if (empty.childNodes.length > 0 || under === null)
      throw new Error('not an empty region over something');
    const before = under.getBoundingClientRect().top;
    empty.remove();
    return before - under.getBoundingClientRect().top;
  });

for (const [width, height] of WIDTHS) {
  test(`at ${String(width)} px the line takes no room from someone who has a device`, async ({
    page,
  }) => {
    await page.addInitScript(withPhone);
    await page.setViewportSize({ width, height });
    await page.goto('./#/events/notifications');
    const first = page.getByRole('switch', { name: 'Camera offline' });
    await expect(first).toBeVisible();
    await expect(page.getByText(WORDS)).toHaveCount(0);
    const tab = page.getByRole('tabpanel', { name: 'Notifications' });
    const empty = '[role="status"]:empty:has(+ div [role="switch"], + ul [role="switch"])';
    expect(await roomOf(tab.locator(empty).first())).toBe(0);
  });
}

for (const [width, height] of WIDTHS) {
  test(`at ${String(width)} px a changed filter is not lost to its close or the browser's Back`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height });
    await page.goto('./#/live');
    await expect(page.getByRole('navigation').first()).toBeVisible();
    await page.evaluate(() => {
      window.location.hash = '#/events?newFilter=notify';
    });
    const editor = page.getByRole('region', { name: 'New filter: conditions' });
    await editor.getByRole('textbox', { name: 'Name' }).fill('Back gate');
    const asks = page.getByRole('dialog', { name: 'Leave the filter?' });
    const close = async () => {
      if (width < 1230)
        await page
          .getByRole('dialog', { name: 'New filter' })
          .getByRole('button', { name: 'Close' })
          .click();
      else await page.getByRole('button', { name: 'Back to the results' }).click();
    };
    await close();
    for (const name of ['Keep editing', 'Discard changes', 'Save and continue'])
      await expect(asks.getByRole('button', { name })).toBeInViewport({ ratio: 1 });
    await asks.getByRole('button', { name: 'Keep editing' }).click();

    await page.evaluate(() => {
      window.history.back();
    });
    await expect(asks).toContainText('This opens another page.');
    await expect(page).toHaveURL(/#\/events/);
    await asks.getByRole('button', { name: 'Keep editing' }).click();
    await expect(editor.getByRole('textbox', { name: 'Name' })).toHaveValue('Back gate');

    await close();
    await asks.getByRole('button', { name: 'Save and continue' }).click();
    await expect(editor).toBeHidden();
    await expect(asks).toBeHidden();
    if (width < 1230) await page.getByRole('button', { name: /^Saved filter/ }).click();
    await expect(page.getByText('Back gate', { exact: true }).first()).toBeVisible();
  });
}
