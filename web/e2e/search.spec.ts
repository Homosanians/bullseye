import type { Locator, Page } from '@playwright/test';
import { fontsReady, settledBox } from './boxes';
import { expect, test } from './fixtures';
import { hitArea } from './hitArea';
import { expectNoSidewaysScroll, resultsTitle } from './layout';

/*
 * The Search screen over the mocked box: the filters, the results, the player and the way on to
 * the timeline, on a desktop and on a phone. The mock's data is made relative to the page's
 * clock, so the clock is fixed first.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function open(page: Page, address = './#/search') {
  await page.clock.setFixedTime(NOW);
  await page.goto(address);
  const region = page.getByRole('region', { name: 'Events' });
  await expect(resultsTitle(region)).toBeVisible();
  return region;
}

/** The results: one element each, in their day sections. */
const results = (region: Locator) => region.locator('section[aria-label] > ul > li');

async function chooseTime(page: Page, option: string) {
  await page.getByRole('button', { name: /^Time: / }).click();
  await page
    .getByRole('dialog', { name: 'Time' })
    .getByRole('combobox', { name: 'Quick ranges' })
    .click();
  await page.getByRole('option', { name: option }).click();
}

test.describe('on a desktop', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test('yesterday, two cameras and a kind show only those, and a result opens in the timeline', async ({
    page,
  }) => {
    const region = await open(page);
    await expect(page.getByRole('button', { name: /^Time: / })).toContainText('Last 24 hours');

    await chooseTime(page, 'Yesterday');
    await expect(page.getByRole('button', { name: /^Time: / })).toContainText('Yesterday');
    const filters = region.getByRole('region', { name: 'Event filters' });
    // Every camera is ticked (ticked = shown): cleared, then two ticked.
    await filters.getByRole('checkbox', { name: 'All cameras', exact: true }).uncheck();
    await filters.getByRole('checkbox', { name: 'Gate', exact: true }).check();
    await filters.getByRole('checkbox', { name: 'Yard', exact: true }).check();
    // The default is every detection, shown ticked; the diagnostics are not in Search at all.
    const alarms = filters.getByRole('checkbox', { name: 'Camera alarms', exact: true });
    const analytics = filters.getByRole('checkbox', { name: 'Camera analytics', exact: true });
    await expect(alarms).toBeChecked();
    await expect(analytics).toBeChecked();
    await expect(filters.getByRole('checkbox', { name: /^(Server|Camera status)$/ })).toHaveCount(
      0,
    );
    // Only Person of the camera's analytics: the one kind of one source, not the source.
    await alarms.uncheck();
    await analytics.uncheck();
    await filters.getByRole('checkbox', { name: 'Person, Camera analytics' }).check();

    await expect(page).toHaveURL(
      /#\/events\?show=all&range=yesterday&camera=gate&camera=yard&type=onvif_profile_m\.person$/,
    );
    await expect(region.getByRole('list', { name: 'Active filters' })).toContainText('Gate');
    await expect(region.getByRole('list', { name: 'Active filters' })).toContainText(
      'Person, Camera analytics',
    );
    await expect.poll(() => results(region).count()).toBeGreaterThan(0);
    for (const text of await results(region).allTextContents()) {
      expect(text).toMatch(/Gate|Yard/);
      expect(text).toContain('Person');
    }

    await results(region).first().getByRole('button').first().click();
    // On a desktop the result plays in the Events page's player pane.
    const dialog = page.getByRole('complementary', { name: 'Player' });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByRole('slider', { name: 'Position in the clip' })).toBeVisible();
    await dialog.getByRole('link', { name: 'Open in timeline' }).click();
    await expect(page).toHaveURL(/#\/live\/(gate|yard)\?at=\d+$/);
  });

  test('pictures on screen load first, each a skeleton until then, and the rest load after without scrolling to them', async ({
    page,
  }) => {
    const region = await open(page, './?stillDelay=800#/search?range=30d');
    await region.getByRole('radio', { name: 'List', exact: true }).check({ force: true });
    const rows = results(region);
    await expect(rows).toHaveCount(50);
    // On its way, a picture is a skeleton at its size.
    await expect(
      region.locator('[data-still="loading"] [data-testid="skeleton-bone"]').first(),
    ).toBeVisible();

    // Scrolled to the middle: the pictures on the screen come before any further down.
    await rows.nth(30).scrollIntoViewIfNeeded();
    // On screen is a picture inside the results' own scroll box, which is smaller than the window.
    const onScreen = await rows.evaluateAll((items) => {
      let scroller = items[0]?.parentElement ?? null;
      while (scroller && !/auto|scroll/.test(getComputedStyle(scroller).overflowY)) {
        scroller = scroller.parentElement;
      }
      const view = scroller?.getBoundingClientRect() ?? new DOMRect(0, 0, 0, window.innerHeight);
      return items.flatMap((item, index) => {
        // The picture's own slot, not the row: a row cut by the edge may hide its picture.
        const box = (item.querySelector('[data-still]') ?? item).getBoundingClientRect();
        return box.bottom > view.top && box.top < view.bottom ? [index] : [];
      });
    });
    expect(onScreen).toContain(30);
    // In order from the top, row 30 alone would wait about 8 s (30 ahead of it, 3 at a time, 0.8 s each).
    for (const index of onScreen) {
      await expect(rows.nth(index).locator('[data-still="picture"]')).toHaveCount(1, {
        timeout: 6_000,
      });
    }
    await expect(rows.nth(49).locator('[data-still="picture"]')).toHaveCount(0);

    // Nothing is dropped: the rest load too, the bottom one without being scrolled to.
    await expect(region.locator('[data-still="picture"]')).toHaveCount(50, { timeout: 40_000 });
    const asked = await page.evaluate(
      () => (window as unknown as { __stillLog: string[] }).__stillLog,
    );
    expect(new Set(asked).size).toBe(50);
  });

  test('a sentence ranks one result per object, best first, each with its reason in words', async ({
    page,
  }) => {
    await page.clock.setFixedTime(NOW);
    await page.goto('./?modules=smart_search#/events?show=all');
    const field = page.getByRole('searchbox', { name: 'Describe what you are looking for' });
    await field.fill('red jacket yesterday');
    await field.press('Enter');

    // Yesterday is a chip; removing it keeps the word in the sentence.
    const chips = page.getByRole('list', { name: 'Taken from your description' });
    await chips.getByRole('button', { name: 'Remove yesterday' }).click();
    await expect(chips).toHaveCount(0);

    await expect(page.getByText('Best matches first')).toBeVisible();
    const ranked = page.locator('li[data-reason]');
    await expect(ranked).toHaveCount(2);
    await expect(ranked.first()).toContainText(
      /(Top colour: red|Matches your words), strong \d\.\d\d/,
    );
    for (const line of await ranked.allTextContents()) {
      expect(line).not.toContain('·');
      expect(line).not.toMatch(/\d\s*%/);
    }
    await expectNoSidewaysScroll(page, 'the ranked results');
  });

  test('the results are cards in a grid, and the list switch makes them rows', async ({ page }) => {
    const region = await open(page);
    const first = results(region).first();
    const card = await settledBox(first);
    expect(card.width).toBeGreaterThanOrEqual(220);
    await region.getByRole('radio', { name: 'List', exact: true }).check({ force: true });
    await expect
      .poll(async () => (await first.boundingBox())?.width ?? 0)
      .toBeGreaterThan(card.width);
    await expectNoSidewaysScroll(page, '#/search list');
  });

  for (const width of [1440, 1024]) {
    test(`at ${String(width)} px everything in the filter column stays inside it`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      // The default search: a camera rule with a long name under Camera alarms, every group open.
      const region = await open(page);
      await fontsReady(page);
      const column = region.getByRole('region', { name: 'Event filters' });
      const edges = await column.evaluate((element) => {
        const right = element.getBoundingClientRect().right;
        const over = [...element.querySelectorAll('input, label, button, li, h3')]
          .map((child) => ({ child, box: child.getBoundingClientRect() }))
          .filter(({ box }) => box.width > 0 && box.right > right + 0.5)
          .map(
            ({ child, box }) =>
              `${child.tagName} "${child.textContent.slice(0, 30)}" ends at ${String(box.right)}`,
          );
        return { right, over, sideways: element.scrollWidth > element.clientWidth };
      });
      expect(edges.over, `past the column's right edge at ${String(edges.right)}`).toEqual([]);
      expect(edges.sideways).toBe(false);
      // The camera's rule with a long name ends in an ellipsis inside the column, whole in its tooltip.
      const long = column.locator(
        'span[title="Object left behind near the south loading bay gate"]',
      );
      await expect(long).toBeVisible();
      expect(await long.evaluate((element) => element.scrollWidth > element.clientWidth)).toBe(
        true,
      );
      // The camera search fills the column and ends at its padding.
      const field = await column
        .getByRole('searchbox', { name: 'Search cameras' })
        .locator('xpath=..')
        .boundingBox();
      expect((field?.x ?? 0) + (field?.width ?? Infinity)).toBeLessThanOrEqual(edges.right);
      // The results start right of the column, never under it.
      const content = await resultsTitle(region).boundingBox();
      expect(content?.x ?? 0).toBeGreaterThanOrEqual(edges.right);
      await expectNoSidewaysScroll(page, `#/search at ${String(width)} px`);
    });
  }

  test('the address restores a search', async ({ page }) => {
    const region = await open(page, './#/search?tab=events&range=7d&camera=gantry');
    await expect(page.getByRole('button', { name: /^Time: / })).toContainText('Last 7 days');
    await expect(region.getByRole('button', { name: 'Remove Gantry' })).toBeVisible();
    for (const text of await results(region).allTextContents()) expect(text).toContain('Gantry');
  });

  test('the cameras are a tree under All cameras, ticked when shown, which clears them all and ticks them again', async ({
    page,
  }) => {
    const region = await open(page);
    const filters = region.getByRole('region', { name: 'Event filters' });
    const tree = filters.getByRole('group', { name: 'Cameras' });
    const all = tree.getByRole('checkbox', { name: 'All cameras' });
    const cameras = tree.getByRole('checkbox');
    // No camera filter: every camera is shown, so every box is ticked, and no line says so.
    await expect(all).toBeChecked();
    await expect(filters.locator('p', { hasText: /^All cameras$/ })).toHaveCount(0);
    // The parent row is as tall as a camera's, and the cameras sit indented under it.
    const parent = await all.locator('xpath=ancestor::label').boundingBox();
    const gate = await tree
      .getByRole('checkbox', { name: 'Gate', exact: true })
      .locator('xpath=ancestor::label')
      .boundingBox();
    expect(gate?.height).toBe(parent?.height);
    expect(gate?.x ?? 0).toBeGreaterThan(parent?.x ?? 0);
    const count = await cameras.count();
    for (let index = 0; index < count; index += 1) await expect(cameras.nth(index)).toBeChecked();
    await filters.getByRole('checkbox', { name: 'Gate', exact: true }).uncheck();
    await expect(page).not.toHaveURL(/camera=gate/);
    await expect(page).toHaveURL(/camera=yard/);
    expect(await all.evaluate((box) => (box as HTMLInputElement).indeterminate)).toBe(true);
    // A mixed box ticks all, which is no filter again; ticked, it clears all, which shows nothing.
    await all.click();
    await expect(page).toHaveURL(/#\/events\?show=all&range=24h$/);
    await all.click();
    await expect(page).toHaveURL(/#\/events\?show=all&range=24h&camera=$/);
    for (let index = 0; index < count; index += 1)
      await expect(cameras.nth(index)).not.toBeChecked();
    await expect(region.getByText('No camera chosen')).toBeVisible();
    // Searched, the parent ticks only the cameras that match.
    await filters.getByRole('searchbox', { name: 'Search cameras' }).fill('gat');
    await tree.getByRole('checkbox', { name: 'All matching cameras' }).check();
    await expect(page).toHaveURL(/camera=gate$/);
    // A ticked camera that does not match another search stays listed, and can be cleared there.
    await filters.getByRole('searchbox', { name: 'Search cameras' }).fill('yar');
    const gateBox = tree.getByRole('checkbox', { name: 'Gate', exact: true });
    await expect(gateBox).toBeChecked();
    // Cleared, it no longer matches nor is ticked, so it leaves the list (a plain click: `uncheck`
    // would wait for a box that is gone).
    await gateBox.click();
    await expect(page).toHaveURL(/#\/events\?show=all&range=24h&camera=$/);
    await expect(gateBox).toHaveCount(0);
  });

  test('an older address that names a camera still shows that camera alone, ticked', async ({
    page,
  }) => {
    const region = await open(page, './#/search?tab=events&range=24h&camera=gate');
    const tree = region.getByRole('region', { name: 'Event filters' }).getByRole('group', {
      name: 'Cameras',
    });
    await expect(tree.getByRole('checkbox', { name: 'Gate', exact: true })).toBeChecked();
    await expect(tree.getByRole('checkbox', { name: 'Yard', exact: true })).not.toBeChecked();
    await expect(page).toHaveURL(/camera=gate$/);
  });

  test('a new event comes into the list by itself and what is in view stays in place', async ({
    page,
  }) => {
    await expectLiveInsert(page);
  });
});

/**
 * A new event of the gate comes into its search by itself: at the top it shows first with its
 * arrival, and once scrolled down the result in view does not move. `still`: the person asked for
 * reduced motion, and the arrival does not move.
 */
async function expectLiveInsert(page: Page, still = false) {
  const region = await open(page, './#/search?camera=gate');
  await fontsReady(page);
  const say = (id: string, secondsAgo: number) =>
    page.evaluate(
      ({ id, start }) =>
        (window as unknown as { __cameraSays: (event: unknown) => boolean }).__cameraSays({
          id,
          source: 'onvif_profile_t',
          kind: 'motion',
          cameraId: 'gate',
          severity: 'info',
          start,
          end: null,
          message: 'Gate: motion',
        }),
      { id, start: new Date(NOW.getTime() - secondsAgo * 1000).toISOString() },
    );
  const count = async () =>
    Number(((await resultsTitle(region).textContent()) ?? '').replace(/\D/g, ''));

  // At the top, the new one shows first, with its arrival, and the count follows.
  const before = await count();
  expect(await say('live-top', 1)).toBe(true);
  const top = results(region).first();
  await expect(top).toHaveAttribute('data-event-id', 'live-top');
  await expect(top).toHaveAttribute('data-fresh', 'true');
  await expect.poll(count).toBe(before + 1);
  await expect(region.getByRole('button', { name: /new results?/ })).toHaveCount(0);
  const animations = await top.evaluate((node) => getComputedStyle(node).animationName);
  expect(animations).toContain('result-glow');
  if (still) expect(animations).not.toContain('result-arrive');
  else expect(animations).toContain('result-arrive');

  // Scrolled down: the result in view stays where it was while one goes in above it.
  const watched = results(region).nth(12);
  await watched.scrollIntoViewIfNeeded();
  const id = await watched.getAttribute('data-event-id');
  const held = region.locator(`[data-event-id="${id ?? ''}"]`);
  // The list is scrolled: what goes in above would push the watched result down.
  expect(
    await held.evaluate((node) => {
      let box = node.parentElement;
      while (box && !/auto|scroll/.test(getComputedStyle(box).overflowY)) box = box.parentElement;
      return box?.scrollTop ?? 0;
    }),
  ).toBeGreaterThan(0);
  const was = await settledBox(held);
  expect(await say('live-scrolled', 0.5)).toBe(true);
  await expect(results(region).first()).toHaveAttribute('data-event-id', 'live-scrolled');
  const now = await settledBox(held);
  expect(Math.abs(now.y - was.y)).toBeLessThanOrEqual(1);
  // Nothing took the focus.
  expect(await page.evaluate(() => document.activeElement === document.body)).toBe(true);
}

test.describe('on a phone', () => {
  test.use({ viewport: { width: 375, height: 812 }, hasTouch: true, isMobile: true });

  test('a new event comes into the rows by itself, the row in view stays, and reduced motion keeps it still', async ({
    page,
  }) => {
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await expectLiveInsert(page, true);
  });

  /** Every button, link, checkbox and field in `scope` is a finger's size. */
  async function expectTouchTargets(scope: Locator, where: string) {
    const sizes: string[] = [];
    const check = async (element: Locator, what: string) => {
      if (!(await element.isVisible())) return;
      const box = await element.boundingBox();
      if (box && box.width >= 43.5 && box.height >= 43.5) return;
      // Drawn smaller than its target (a chip's remove button): what a finger finds of it counts.
      const reach = await hitArea(element);
      if (reach.width < 44 || reach.height < 44) {
        sizes.push(`${what} ${String(reach.width)}x${String(reach.height)}`);
      }
    };
    for (const role of ['button', 'link', 'searchbox'] as const) {
      for (const element of await scope.getByRole(role).all()) {
        await check(
          element,
          `${role} "${(await element.getAttribute('aria-label')) ?? (await element.innerText()).slice(0, 30)}"`,
        );
      }
    }
    // A select is a button inside its 44 px box.
    for (const select of await scope.getByRole('combobox').all()) {
      await check(select.locator('xpath=..'), 'a select');
    }
    for (const box of await scope.getByRole('checkbox').all()) {
      await check(box.locator('xpath=ancestor::label'), 'a checkbox');
    }
    expect(sizes, `targets under 44 px in ${where}`).toEqual([]);
  }

  test('the screen fits 375 px with rows, chips and targets of a finger', async ({ page }) => {
    const region = await open(page, './#/search?tab=events&range=7d&camera=gate&camera=yard');
    await expectNoSidewaysScroll(page, '#/search');
    await expect(region.getByRole('radio', { name: 'List', exact: true })).toHaveCount(0);
    await expect(region.getByRole('radio', { name: 'Footage' })).toHaveCount(0);

    const row = results(region).first();
    await fontsReady(page);
    const before = await settledBox(row);
    expect(before.height).toBeGreaterThanOrEqual(72);
    await expectTouchTargets(region, '#/search');

    // More pages do not move the rows already there.
    // The end of the list coming into view loads the next page by itself (the button is the fallback), so only scroll to it.
    await region
      .getByRole('button', { name: 'Load more' })
      .scrollIntoViewIfNeeded({ timeout: 3000 })
      .catch(() => undefined);
    await expect.poll(() => results(region).count()).toBeGreaterThan(50);
    // Loading scrolls the list, so the row's place on the screen moves; its size and column do not.
    await expect
      .poll(async () => {
        const box = await row.boundingBox();
        return box ? [box.x, box.width, box.height].map(Math.round) : [];
      })
      .toEqual([before.x, before.width, before.height].map(Math.round));
    await expectNoSidewaysScroll(page, '#/search after load more');
  });

  test('the filter sheet and the player fit 375 px with targets of a finger', async ({ page }) => {
    const region = await open(page);
    // One filter control on a phone: the conditions are the saved filters' menu's last row.
    await region.getByRole('button', { name: /^Saved filter/ }).click();
    await page.getByRole('menuitem', { name: /^Edit conditions/ }).click();
    const sheet = page.getByRole('dialog', { name: 'Filters' });
    await expect(sheet).toBeVisible();
    // All cameras is a row of the tree, as tall as each camera's row under it.
    const parent = await sheet
      .getByRole('checkbox', { name: 'All cameras' })
      .locator('xpath=ancestor::label')
      .boundingBox();
    const gate = await sheet
      .getByRole('checkbox', { name: 'Gate', exact: true })
      .locator('xpath=ancestor::label')
      .boundingBox();
    expect(gate?.height).toBe(parent?.height);
    await sheet.getByRole('checkbox', { name: 'All cameras', exact: true }).uncheck();
    await sheet.getByRole('checkbox', { name: 'Gate', exact: true }).check();
    await expectNoSidewaysScroll(page, '#/search with the filter sheet open');
    await expectTouchTargets(sheet, 'the filter sheet');
    await sheet.getByRole('button', { name: /^Show/ }).click();
    await expect(sheet).toBeHidden();

    await results(region).first().getByRole('button').first().click();
    const player = page.getByRole('dialog');
    await expect(player.getByRole('slider', { name: 'Position in the clip' })).toBeVisible();
    await expectNoSidewaysScroll(page, '#/search with the player open');
    await expectTouchTargets(player, 'the player');
    await player.getByRole('link', { name: 'Open in timeline' }).click();
    await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  });

  test('the more menu of a row opens it in the timeline', async ({ page }) => {
    const region = await open(page, './#/search?camera=gate');
    await results(region)
      .first()
      .getByRole('button', { name: /^More for / })
      .click();
    await results(region).first().getByRole('menuitem', { name: 'Open in timeline' }).click();
    await expect(page).toHaveURL(/#\/live\/gate\?at=\d+$/);
  });
});

test.describe('for a user who may watch live only', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test('there is no Footage tab and no Play', async ({ page }) => {
    const region = await open(page, './?as=live#/search?range=30d');
    await expect(region.getByRole('radio', { name: 'Footage' })).toHaveCount(0);
    const rows = results(region).filter({ hasText: 'Live view only' });
    await expect(rows.first()).toBeVisible();
    await rows.first().getByRole('button').first().click();
    // The Events page's player pane at this width (a dialog on a phone).
    const dialog = page.getByRole('dialog').or(page.getByRole('complementary', { name: 'Player' }));
    await expect(dialog.getByText('Live view only for this camera.')).toBeVisible();
    await expect(dialog.getByRole('button', { name: 'Play', exact: true })).toBeDisabled();
    await expect(dialog.getByRole('link', { name: 'Go to live' })).toHaveAttribute(
      'href',
      '#/live/gate',
    );
  });
});
