import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * The Events page over the mocked box (the events page plan): Search and the feed as
 * one page, three columns on a wide screen, two at a mid width, one on a phone; old addresses land
 * on the same results; the selected result plays at once; the saved filters on the left, the
 * selected one's editor under it, Notify me and Rules; my subscriptions and the notices sent.
 */

const NOW = new Date('2026-10-24T12:00:00Z');

async function open(page: Page, address: string) {
  await page.clock.setFixedTime(NOW);
  await page.goto(address);
  const region = page.getByRole('region', { name: 'Events' });
  await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
  return region;
}

const LAYOUTS = [
  { width: 360, layout: 'narrow' },
  { width: 768, layout: 'mid' },
  { width: 1280, layout: 'wide' },
  { width: 1600, layout: 'wide' },
] as const;

type Layout = (typeof LAYOUTS)[number]['layout'];

/**
 * Opens the Filters sheet: a phone's from the saved filters' menu ("Edit conditions", one filter
 * control on the line), a mid width's from its Filters button.
 */
async function openSheet(page: Page, layout: Layout) {
  if (layout === 'narrow') {
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    await page.getByRole('menuitem', { name: /^Edit conditions/ }).click();
  } else {
    await page.getByRole('button', { name: /^Filters/ }).click();
  }
}

/** The selected filter's editor: in the left column on a wide screen, at the top of the Filters sheet otherwise. */
async function editorOf(page: Page, layout: Layout, name: string): Promise<Locator> {
  const editor = page.getByRole('region', { name: `${name}: conditions` });
  if (layout === 'narrow') {
    // A phone edits in a full-screen sheet of its own, from the Filters sheet's "Edit".
    if (!(await editor.isVisible())) {
      const sheet = page.getByRole('dialog', { name: 'Filters' });
      if (!(await sheet.isVisible())) await openSheet(page, layout);
      await sheet.getByRole('button', { name: `Edit ${name}` }).click();
    }
    await expect(editor).toBeVisible();
    return editor;
  }
  if (layout !== 'wide') {
    const sheet = page.getByRole('dialog', { name: 'Filters' });
    if (!(await sheet.isVisible())) await page.getByRole('button', { name: /^Filters/ }).click();
  }
  if (layout === 'wide') {
    // A wide screen edits in the middle column: the row's pencil opens it.
    if (!(await editor.isVisible())) {
      const pencil = page
        .getByRole('navigation', { name: 'Filters' })
        .getByRole('button', { name: `Edit ${name}` });
      await pencil.focus();
      await pencil.click();
    }
  } else {
    // A built-in's editor is folded until asked.
    const unfold = page.getByRole('button', { name: 'Conditions, Save as copy, Notify me' });
    await unfold.or(editor).first().waitFor();
    if (await unfold.isVisible()) await unfold.click();
  }
  await expect(editor).toBeVisible();
  return editor;
}

/** Closes the Filters sheet where there is one. */
async function closeSheet(page: Page, layout: Layout) {
  if (layout === 'wide') return;
  if (layout === 'narrow') {
    // The editor's own sheet, where it is open; then nothing else is over the page.
    const editing = page
      .getByRole('dialog')
      .filter({ has: page.getByRole('region', { name: /: conditions$/ }) });
    if ((await editing.count()) > 0)
      await editing.getByRole('button', { name: 'Close' }).first().click();
    if (!(await page.getByRole('dialog', { name: 'Filters' }).isVisible())) return;
  }
  await page.getByRole('button', { name: /^Show / }).click();
  await expect(page.getByRole('dialog', { name: 'Filters' })).toHaveCount(0);
}

/**
 * A row of the editor's When or Then opens its panel: in place of the editor,
 * or a full-screen sheet on a phone. The panel's scope, and Done to close it.
 */
async function openPanel(page: Page, editor: Locator, label: string) {
  await editor.getByRole('button', { name: new RegExp(`^${label}:`) }).click();
  const sheet = page.getByRole('dialog', { name: label });
  const scope = (await sheet.isVisible()) ? sheet : editor;
  return {
    scope,
    done: () => scope.getByRole('button', { name: 'Done' }).click(),
  };
}

/** "Save as copy" from the editor: a name, and for an administrator who sees it. */
async function saveAs(page: Page, editor: Locator, name: string, everyone = false) {
  await editor.getByRole('button', { name: 'Save as copy' }).click();
  const dialog = page.getByRole('dialog', { name: 'Save as copy' });
  await dialog.getByRole('textbox', { name: 'Name' }).fill(name);
  if (everyone)
    await dialog
      .locator('label')
      .filter({ hasText: /^Everyone$/ })
      .click();
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toHaveCount(0);
}

/** The lists shown: the left column's buttons, the picker's options or the phone's segments and menu (their marks' words left out). */
async function listNames(page: Page, layout: Layout): Promise<string[]> {
  return (await shownNames(page, layout)).map((name) =>
    name.replace(/, (public|private|pinned)$/, ''),
  );
}

async function shownNames(page: Page, layout: Layout): Promise<string[]> {
  if (layout === 'wide')
    return page
      .getByRole('navigation', { name: 'Filters' })
      .locator('button[class*="filtersListButton"] [class*="filtersListName"]')
      .allTextContents();
  if (layout === 'narrow') {
    // All | Detections, then the saved filters behind their menu button (None left out).
    const segments = await page
      .getByRole('radiogroup', { name: 'Show' })
      .locator('label')
      .allTextContents();
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    const saved = await page
      .getByRole('menu', { name: 'Saved filters' })
      .getByRole('menuitemradio')
      .allTextContents();
    await page.getByRole('button', { name: /^Saved filter/ }).click();
    return [...segments, ...saved.filter((name) => name !== 'None')];
  }
  await page.getByRole('combobox', { name: 'Show' }).click();
  const names = await page.getByRole('option').allTextContents();
  await page.keyboard.press('Escape');
  return names;
}

const goTo = (page: Page, hash: string) =>
  page.evaluate((to) => {
    window.location.hash = to;
  }, hash);

for (const { width, layout } of LAYOUTS) {
  test.describe(`at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 900 }, hasTouch: width < 600, isMobile: width < 600 });

    test('an old search link opens the same results, laid out for the width', async ({ page }) => {
      const region = await open(page, './#/search?tab=events&range=7d&camera=gate');
      await expect(page).toHaveURL(/#\/events\?show=all&range=7d&camera=gate$/);
      await expect(region.locator('[data-layout]')).toHaveAttribute('data-layout', layout);
      await expect(region.getByRole('button', { name: 'Remove Gate' })).toBeVisible();
      await expectNoSidewaysScroll(page, `#/events at ${String(width)} px`);

      const rows = region.locator('section[aria-label] > ul > li');
      if (layout === 'narrow') {
        // A phone: the results, the filter sheet, and a result opens the player's sheet.
        await expect(page.getByRole('complementary', { name: 'Player' })).toHaveCount(0);
        await openSheet(page, layout);
        await expect(page.getByRole('dialog', { name: 'Filters' })).toBeVisible();
        await page.getByRole('button', { name: /^Show / }).click();
        await rows.first().getByRole('button').first().click();
        await expect(page.getByRole('dialog', { name: 'Gate' })).toBeVisible();
        await expectNoSidewaysScroll(page, `#/events with the player at ${String(width)} px`);
        return;
      }
      // Wider: the first result is selected and plays at once, its details under it.
      const pane = page.getByRole('complementary', { name: 'Player' });
      await expect(pane.getByRole('region', { name: 'Gate' })).toBeVisible();
      await expect(rows.first()).toHaveAttribute('aria-current', 'true');
      await expect(pane.getByText('When')).toBeVisible();
      await expect(pane.getByRole('toolbar', { name: 'Player' })).toBeVisible();
      // In the results Down moves the selection and the focus with it; the player follows.
      await rows.first().getByRole('button').first().focus();
      await page.keyboard.press('ArrowDown');
      await expect(rows.nth(1)).toHaveAttribute('aria-current', 'true');
      await expect(rows.nth(1).getByRole('button').first()).toBeFocused();
      await page.keyboard.press('ArrowUp');
      await expect(rows.first()).toHaveAttribute('aria-current', 'true');
      if (layout === 'wide') {
        await expect(region.getByRole('navigation', { name: 'Filters' })).toBeVisible();
        // The page fills the width: the player's column reaches the right edge.
        const box = await pane.boundingBox();
        if (!box) throw new Error('the player has no box');
        expect(box.x + box.width).toBeGreaterThan(width - 4);
        expect(box.width).toBeGreaterThanOrEqual(400);
      }
    });

    test('the owner walk, an admin: the public filter Входная дверь with its preview, Ann and Ivan subscribed, the notices sent with its revision', async ({
      page,
    }) => {
      await open(page, './#/events?show=detections');
      // An admin makes the public filter from Detections: a person.
      const detections = await editorOf(page, layout, 'Detections');
      const objects = await openPanel(page, detections, 'Objects');
      await objects.scope
        .getByRole('region', { name: 'Objects' })
        .getByRole('checkbox', { name: 'Person' })
        .click();
      await objects.done();
      await expect(detections.getByRole('button', { name: 'Discard' })).toBeVisible();
      await saveAs(page, detections, 'Входная дверь', true);
      await expect(page).toHaveURL(/#\/events\?filter=[^&]+$/);
      const door = await editorOf(page, layout, 'Входная дверь');
      // The preview shows what it would have matched.
      await expect(
        door.getByText(
          /^Would have matched [\d,]+\+? times? in the last 24 h$|^Would have matched once/,
        ),
      ).toBeVisible();
      await expect(door.getByRole('region', { name: 'Rules' })).toBeVisible();
      await expectNoSidewaysScroll(page, `the editor at ${String(width)} px`);
      await closeSheet(page, layout);
      expect(await listNames(page, layout)).toContain('Входная дверь');

      // Ann subscribes with critical push, Ivan (Ben in the mock) with e-mail: set by the admin.
      await goTo(page, '#/events/notifications');
      const others = page.getByRole('region', { name: 'Subscriptions of others' });
      await expect(others).toBeVisible();
      const subscribe = async (user: string, level: 'Critical' | null, email: boolean) => {
        await others.getByRole('combobox', { name: 'User' }).click();
        await page.getByRole('option', { name: user }).click();
        await others.getByRole('combobox', { name: 'Subscribe them to' }).click();
        await page.getByRole('option', { name: 'Входная дверь' }).click();
        if (level !== null)
          await others
            .locator('label')
            .filter({ hasText: new RegExp(`^${level}$`) })
            .click();
        if (email) {
          await others.getByRole('switch', { name: 'Custom for this filter' }).click();
          await others.getByRole('checkbox', { name: 'E-mail' }).check();
          await others.getByRole('checkbox', { name: 'Push' }).uncheck();
        }
        await others.getByRole('button', { name: 'Subscribe them' }).click();
      };
      await subscribe('Ann', 'Critical', false);
      await expect(page.getByRole('list', { name: 'Their subscriptions' })).toContainText(
        'Critical, set by admin',
      );
      await subscribe('Ben', null, true);
      await expect(page.getByRole('list', { name: 'Their subscriptions' })).toContainText(
        'Normal, custom: E-mail, set by admin',
      );

      // The notices sent show the filter with its revision, its channel and its level.
      await goTo(page, '#/events');
      await goTo(page, '#/events/notifications');
      const log = page.getByRole('table');
      await expect(log.getByRole('row').filter({ hasText: 'Входная дверь' }).first()).toBeVisible();
      await expect(
        log
          .getByRole('row')
          .filter({ hasText: /AnnВходная дверь1PushCriticalSent/ })
          .first(),
      ).toBeVisible();
      await expect(
        log
          .getByRole('row')
          .filter({ hasText: /BenВходная дверь1E-mailNormalSent/ })
          .first(),
      ).toBeVisible();
      await expectNoSidewaysScroll(page, `My subscriptions at ${String(width)} px`);
    });

    test('the owner walk, a viewer: a private filter Мои машины, in Events, the Feed tab and the timeline', async ({
      page,
    }) => {
      // ?as=view signs the mocked box in as Ann, View only on every camera.
      await open(page, './?as=view#/events?show=detections');
      const detections = await editorOf(page, layout, 'Detections');
      // A viewer saves private filters only: no "Who sees it", no Rules.
      await expect(detections.getByRole('region', { name: 'Rules' })).toHaveCount(0);
      const objects = await openPanel(page, detections, 'Objects');
      await objects.scope
        .getByRole('region', { name: 'Objects' })
        .getByRole('checkbox', { name: 'Vehicle' })
        .click();
      await objects.done();
      await saveAs(page, detections, 'Мои машины');
      await expect(page).toHaveURL(/#\/events\?filter=[^&]+$/);
      const mine = await editorOf(page, layout, 'Мои машины');
      await expect(mine.getByRole('button', { name: 'Delete filter' })).toBeVisible();
      await closeSheet(page, layout);
      expect(await listNames(page, layout)).toContain('Мои машины');

      if (layout === 'narrow') return;
      // Live's Feed tab beside one camera's timeline offers it, and lists under it.
      await goTo(page, '#/live/gate');
      const time = page.getByRole('region', { name: 'Time' });
      await time.getByRole('tab', { name: 'Feed' }).click();
      await time.getByRole('combobox', { name: 'Show' }).click();
      await page.getByRole('option', { name: 'Мои машины' }).click();
      await expect(time.getByRole('combobox', { name: 'Show' })).toHaveText(/Мои машины/);

      // The grid's timeline marks it too: View options › Timeline events lists it.
      await goTo(page, '#/live');
      await page.getByRole('button', { name: 'View options' }).click();
      const options = page.getByRole('dialog', { name: 'View options' });
      await options.getByRole('combobox', { name: 'Timeline events' }).click();
      await page.getByRole('option', { name: 'Мои машины' }).click();
      await expect(options.getByRole('combobox', { name: 'Timeline events' })).toHaveText(
        /Мои машины/,
      );
    });
  });
}

test.describe('on a wide screen', () => {
  // No list chosen before on this browser: the page opens on Detections.
  test.use({ viewport: { width: 1600, height: 1000 }, feedChoice: null });

  test('an old alerts link opens Detections, and a search on All events is saved as a filter, on the left and on Live', async ({
    page,
  }) => {
    const region = await open(page, './#/alerts');
    await expect(page).toHaveURL(/#\/events\?show=detections$/);
    const lists = region.getByRole('navigation', { name: 'Filters' });
    await expect(lists.getByRole('button', { name: /^Detections/ })).toHaveAttribute(
      'aria-current',
      'true',
    );

    // The owner's walk, on the mock (it has no Dune footage: Gate stands in): a search on All
    // events for Gate, Person, yesterday.
    await lists.getByRole('button', { name: /^All events/ }).click();
    await page.getByRole('combobox', { name: 'Time' }).click();
    await page.getByRole('option', { name: 'Yesterday' }).click();
    const filters = region.getByRole('region', { name: 'Event filters' });
    await filters.getByRole('checkbox', { name: 'All cameras' }).click();
    // The search's own cameras: after the filter editor's lists in the column.
    await filters.getByRole('checkbox', { name: 'Gate', exact: true }).last().click();
    await filters.getByRole('checkbox', { name: 'Camera alarms', exact: true }).last().click();
    await filters.getByRole('checkbox', { name: 'Vehicle, Camera analytics' }).last().click();
    await expect(page).toHaveURL(/#\/events\?show=all&range=yesterday&camera=gate&/);
    const rows = region.locator('section[aria-label] > ul > li');
    await expect(rows.first()).toHaveAttribute('aria-current', 'true');
    const pane = page.getByRole('complementary', { name: 'Player' });
    await expect(pane.getByRole('region', { name: 'Gate' })).toBeVisible();

    // "Save as filter" on All events (the E1 follow-up: any list) keeps the search's cameras and kinds.
    const editor = await editorOf(page, 'wide', 'All events');
    await saveAs(page, editor, 'Gate people');
    await expect(lists.getByRole('button', { name: /^Gate people(?!:)/ })).toHaveAttribute(
      'aria-current',
      'true',
    );
    // A filter keeps what, never when: the time stays a search over it.
    await expect(page).toHaveURL(/#\/events\?filter=[^&]+&range=yesterday$/);

    // It is a feed tab on Live too: the Feed picker beside the camera's timeline offers it.
    await page.goto('./#/live/gate');
    const time = page.getByRole('region', { name: 'Time' });
    await time.getByRole('tab', { name: 'Feed' }).click();
    await time.getByRole('combobox', { name: 'Show' }).click();
    await expect(page.getByRole('option', { name: 'Gate people' })).toBeVisible();
  });
});

test.describe('for a user who may watch live only', () => {
  test.use({ viewport: { width: 1280, height: 900 } });

  test('the detections open with no player: the details and the way to live', async ({ page }) => {
    const asked: string[] = [];
    page.on('request', (request) => {
      asked.push(new URL(request.url()).pathname);
    });
    const region = await open(page, './?as=live#/events?show=detections');
    const pane = page.getByRole('complementary', { name: 'Player' });
    await expect(pane.getByText('Live view only for this camera.')).toBeVisible();
    await expect(pane.getByRole('link', { name: 'Go to live' })).toBeVisible();
    await expect(pane.getByText('When')).toBeVisible();
    await expect(pane.locator('video')).toHaveCount(0);
    await expect(region.locator('section[aria-label] > ul > li').first()).toHaveAttribute(
      'aria-current',
      'true',
    );
    expect(asked.filter((path) => /coverage|\/clip|\/play/.test(path))).toEqual([]);
  });
});

for (const { width, layout } of [...LAYOUTS, { width: 1750, layout: 'wide' as const }]) {
  test.describe(`the left column at ${String(width)} px`, () => {
    test.use({ viewport: { width, height: 1000 } });

    for (const editing of [false, true]) {
      test(`one line a row; its pencil never covers its count, nothing runs past its column${editing ? ', while editing' : ''}`, async ({
        page,
      }) => {
        await open(page, './#/events?filter=rule-gate');
        const atRest =
          layout === 'wide'
            ? await page
                .locator('[class*="eventsLeft"] [class*="filtersItemRow"]')
                .first()
                .boundingBox()
            : null;
        if (editing) await editorOf(page, layout, 'Gate');
        // A wide screen lists the filters in the left column; narrower ones show them in a picker
        // (no rows), and the whole page must not scroll sideways.
        const column =
          layout === 'wide' ? page.locator('[class*="eventsLeft"]') : page.locator('html');
        const rows = column.locator('[class*="filtersItemRow"]');
        if (layout === 'wide') await expect(rows.first()).toBeVisible();
        // Editing keeps the column's width and inset: the rows stand where they stood.
        if (atRest) {
          const now = await rows.first().boundingBox();
          expect(now?.x, 'a row moved left').toBeCloseTo(atRest.x, 0);
          expect(now?.width, 'a row grew').toBeCloseTo(atRest.width, 0);
        }
        for (let at = 0; at < (await rows.count()); at++) {
          const row = rows.nth(at);
          if (!(await row.isVisible())) continue;
          await row.hover();
          const found = await row.evaluate((element) => {
            const box = (one: Element) => one.getBoundingClientRect();
            const shown = (one: Element) => {
              for (let up: Element | null = one; up; up = up.parentElement) {
                if (getComputedStyle(up).opacity === '0') return false;
              }
              return true;
            };
            const button = element.querySelector('[class*="filtersListButton"]');
            const pencil = element.querySelector('[class*="filtersEditButton"]');
            const count = element.querySelector('[class*="filtersCount"]');
            const name = element.querySelector('[class*="filtersListName"]');
            const a = pencil && shown(pencil) ? box(pencil) : null;
            const b = count && shown(count) ? box(count) : null;
            return {
              height: button ? box(button).height : 32,
              name: name ? box(name).width : Infinity,
              spills: button ? button.scrollWidth - button.clientWidth : 0,
              covered:
                a !== null &&
                b !== null &&
                a.width > 0 &&
                a.left < b.right &&
                b.left < a.right &&
                a.top < b.bottom &&
                b.top < a.bottom,
            };
          });
          expect(found.height, `row ${String(at)}: one line, 32 px`).toBeCloseTo(32, 0);
          expect(found.spills, `row ${String(at)} runs past its edge`).toBeLessThanOrEqual(1);
          expect(found.covered, `row ${String(at)}: the pencil over the count`).toBe(false);
          // The name keeps room for a word or two; a long one ends in an ellipsis.
          expect(found.name, `row ${String(at)}: the name squeezed`).toBeGreaterThanOrEqual(60);
        }
        if (layout === 'wide') {
          // A selected row and its hovered neighbour never touch: a gap between
          // their highlights.
          const selected = column.locator('[class*="filtersListButton"][aria-current="true"]');
          const next = column
            .locator('[class*="filtersItemRow"]', { has: selected })
            .locator(
              'xpath=ancestor::li[1]/following-sibling::li[1]//button[contains(@class, "filtersListButton")]',
            );
          if ((await next.count()) > 0) {
            await next.first().hover();
            const a = await selected.boundingBox();
            const b = await next.first().boundingBox();
            if (a && b)
              expect(b.y - (a.y + a.height), 'highlights touch').toBeGreaterThanOrEqual(1.5);
          }
        }
        const spills = await column.evaluate(
          (element) => element.scrollWidth - element.clientWidth,
        );
        expect(spills, 'the column scrolls sideways').toBeLessThanOrEqual(1);
      });
    }
  });
}

test.describe('Why is this here? at 1280 px, dark', () => {
  test.use({ viewport: { width: 1280, height: 900 } });
  test.beforeEach(async ({ page }) => {
    await page.addInitScript(() => {
      window.localStorage.setItem('bullseye.theme', 'dark');
    });
  });

  test('a result of a saved filter opens its conditions and what happened, as rows with icons', async ({
    page,
  }) => {
    const region = await open(page, './#/events?filter=rule-gate');
    await expect(region.locator('section[aria-label] > ul > li').first()).toHaveAttribute(
      'aria-current',
      'true',
    );
    const pane = page.getByRole('complementary', { name: 'Player' });
    const why = pane.getByRole('button', { name: 'Why is this here?' });
    await expect(why).toHaveAttribute('aria-expanded', 'false');
    // Closed, the pane holds the link alone: the pause is the panel's.
    await expect(pane.getByRole('button', { name: /^Pause notifications/ })).toHaveCount(0);
    await why.click();
    await expect(why).toHaveAttribute('aria-expanded', 'true');
    await expect(pane.getByText(/^Matches Gate/)).toBeVisible();
    const conditions = pane.getByRole('list', { name: 'Conditions' }).getByRole('listitem');
    await expect(conditions.first()).toBeVisible();
    for (const row of await conditions.all()) {
      await expect(row.getByRole('img')).toHaveAttribute(
        'aria-label',
        /^(Matched|Not matched|Counted at the time)$/,
      );
    }
    // A zone's row names the zone the object entered.
    await expect(conditions.filter({ hasText: 'In its zone' })).toHaveText(/In its zone\s*Gate/);
    const happened = pane.getByRole('list', { name: 'What happened' }).getByRole('listitem');
    await expect(happened.first()).toBeVisible();
    const words = [...(await conditions.allTextContents()), ...(await happened.allTextContents())];
    for (const line of words) expect(line).not.toMatch(/·|; |\(skipped\)|Working it out/);
    await expect(pane.getByText(/Loading|Working it out/)).toHaveCount(0);
    // SHOTS_DIR (a local run's choice) keeps a picture of the panel for a review.
    const shots = process.env.SHOTS_DIR;
    if (shots) {
      await pane.getByRole('list', { name: 'What happened' }).scrollIntoViewIfNeeded();
      await page.screenshot({ path: `${shots}/why-panel-open-1280-dark.png` });
    }
  });

  test('a slow answer shows the spinner over the last frame, the play button still answering, never a loading line', async ({
    page,
  }) => {
    // The demo box lists footage slowly (?footageDelay): the next event waits on it.
    await page.clock.setFixedTime(NOW);
    await page.goto('./?footageDelay=4000#/events?filter=rule-gate');
    const region = page.getByRole('region', { name: 'Events' });
    await expect(region.getByText(/^[\d,]+\+? results?$/)).toBeVisible();
    const pane = page.getByRole('complementary', { name: 'Player' });
    const play = pane
      .getByRole('toolbar', { name: 'Player' })
      .getByRole('button', { name: /^(Play|Pause)$/ });
    await expect(pane.locator('[data-zoomable]')).toHaveAttribute('aria-busy', 'true');
    await expect(pane.locator('[data-picture-busy] [data-spinner]')).toBeVisible();
    await expect(play).not.toHaveAttribute('aria-busy');
    await expect(play).toBeEnabled();
    await expect(pane.getByText(/Loading|Waiting for footage/)).toHaveCount(0);
    const shots = process.env.SHOTS_DIR;
    if (shots) await pane.screenshot({ path: `${shots}/player-busy-1280-dark.png` });
  });
});
