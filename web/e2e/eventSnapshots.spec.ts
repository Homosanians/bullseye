import type { Locator, Page } from '@playwright/test';
import { expect, test } from './fixtures';
import { expectNoSidewaysScroll } from './layout';

/*
 * Event pictures over the mocked box: the stills of the search results, the preview a timeline
 * mark shows on hover, and the strip of pictures the scroller opens. The mock draws its stills in
 * memory, so no request leaves for a box that is not there.
 */

/** A picture that has loaded: it has a size of its own. */
async function expectLoaded(image: Locator) {
  await expect(image).toBeVisible();
  await expect
    .poll(() => image.evaluate((node) => (node as HTMLImageElement).naturalWidth))
    .toBeGreaterThan(0);
}

test('the search results show the pictures of their events', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-10-24T12:00:00Z'));
  await page.goto('./#/search');
  const region = page.getByRole('region', { name: 'Events' });
  const pictures = region.locator('[data-still="picture"] img');
  await expectLoaded(pictures.first());
  await expect(pictures.first()).toHaveAttribute('src', /^blob:/);
  await expect(pictures.first()).toHaveAttribute('alt', / at /);
});

test('hovering a timeline mark shows its picture, and the strip is always open beside the scale', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  await expect(person).toBeVisible();

  await person.hover();
  const preview = page.getByRole('tooltip');
  await expect(preview).toBeVisible();
  await expect(preview.getByText('Person')).toBeVisible();
  await expectLoaded(preview.locator('img'));
  await page.mouse.move(0, 0);
  await expect(preview).toHaveCount(0);

  // One camera's standing scale always has its pictures beside it: no toggle.
  const strip = page.getByRole('group', { name: 'Event pictures' });
  await expect(strip).toBeVisible();
  await expectLoaded(strip.locator('img').first());
  await expect(page.getByRole('button', { name: /event pictures$/ })).toHaveCount(0);
});

type Box = { x: number; y: number; width: number; height: number };
const boxOf = async (locator: Locator): Promise<Box> => {
  const box = await locator.boundingBox();
  if (!box) throw new Error('not on screen');
  return box;
};

test('the open strip lies right of the scale, each picture joined to its mark by a plain line', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByRole('button', { name: /^Person, Camera,/ })).toBeVisible();
  const strip = page.getByRole('group', { name: 'Event pictures' });
  const thumbs = strip.getByTestId('event-thumb');
  await expect(thumbs.first()).toBeVisible();
  const count = await thumbs.count();
  await expect(strip.getByTestId('event-connector')).toHaveCount(count);
  // No icon on the lines.
  await expect(strip.getByTestId('event-connector-icon')).toHaveCount(0);
  // No mark's pill on a picture; a kind badge only on a "+N" of mixed kinds, never on a picture of
  // one event, whose mark already shows its kind.
  await expect(strip.locator('[data-shape]')).toHaveCount(0);
  await expect(
    thumbs.and(page.locator(':not([data-hidden])')).locator('[data-kind-badge]'),
  ).toHaveCount(0);
  const badges = await strip.locator('[data-kind-badge]').count();
  expect(badges).toBeLessThanOrEqual(await strip.locator('[data-hidden]').count());
  await expect(strip.locator('[data-kind-icon]')).toHaveCount(badges);

  const scale = await boxOf(page.getByRole('slider', { name: 'Time on the scale' }));
  const right = scale.x + scale.width;
  const markMiddles = await page.getByTestId('event-mark').evaluateAll((all) =>
    all.map((mark) => {
      const rect = mark.getBoundingClientRect();
      return rect.y + rect.height / 2;
    }),
  );
  const connectors = strip.getByTestId('event-connector');
  for (let i = 0; i < count; i += 1) {
    const thumb = await boxOf(thumbs.nth(i));
    // The picture is right of the scale.
    expect(thumb.x).toBeGreaterThanOrEqual(right);
    // The line has a box of its own and runs from the scale, at a mark, to the picture's edge.
    const line = await connectors.nth(i).evaluate((svg) => {
      const box = svg.getBoundingClientRect();
      const one = svg.querySelector('line');
      if (!one) throw new Error('no line');
      const at = (value: string, size: number) =>
        value.endsWith('%') ? (Number.parseFloat(value) / 100) * size : Number.parseFloat(value);
      return {
        box: { x: box.x, y: box.y, width: box.width, height: box.height },
        startX: box.x + at(one.getAttribute('x1') ?? '0', box.width),
        startY: box.y + at(one.getAttribute('y1') ?? '0', box.height),
        endX: box.x + at(one.getAttribute('x2') ?? '0', box.width),
        endY: box.y + at(one.getAttribute('y2') ?? '0', box.height),
        stroke: getComputedStyle(svg).stroke,
      };
    });
    expect(line.box.width).toBeGreaterThan(0);
    expect(line.box.height).toBeGreaterThan(0);
    expect(line.stroke).not.toBe('none');
    expect(Math.abs(line.startX - right)).toBeLessThanOrEqual(1);
    expect(Math.abs(line.endX - thumb.x)).toBeLessThanOrEqual(1);
    expect(markMiddles.some((middle) => Math.abs(middle - line.startY) <= 2)).toBe(true);
    expect(line.endY).toBeGreaterThanOrEqual(thumb.y);
    expect(line.endY).toBeLessThanOrEqual(thumb.y + thumb.height);
  }
});

/** A mark's pill: its drawn size, its motion, and the mark's own (invisible) box. */
async function pillLook(mark: Locator) {
  return mark.evaluate((button) => {
    const pill = button.querySelector('[data-testid="event-mark-icon"]');
    if (!(pill instanceof HTMLElement)) throw new Error('no pill');
    const style = getComputedStyle(pill);
    const rect = pill.getBoundingClientRect();
    const own = getComputedStyle(button);
    return {
      width: rect.width,
      height: rect.height,
      radius: style.borderTopLeftRadius,
      border: style.borderTopWidth,
      animation: style.animationName,
      transition: style.transitionDuration,
      background: own.backgroundColor,
      outline: own.outlineStyle,
    };
  });
}

test('every mark is the same pill, which grows on hover or focus and shrinks back, without a pulse', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  await expect(person).toBeVisible();

  // One pill size for all the marks, single or folded: the least is the same for every one.
  const sizes = await page.getByTestId('event-mark-icon').evaluateAll((all) =>
    all.map((pill) => {
      const rect = pill.getBoundingClientRect();
      return [Math.round(rect.width), Math.round(rect.height)];
    }),
  );
  expect(sizes.length).toBeGreaterThan(1);
  for (const [width, height] of sizes) {
    expect(height).toBe(18);
    expect(width).toBeGreaterThanOrEqual(32);
  }
  const rest = await pillLook(person);
  expect(Math.round(rest.width)).toBe(32);

  await person.hover();
  await expect(person).toHaveAttribute('data-lit', '');
  await expect.poll(async () => (await pillLook(person)).width).toBeGreaterThan(rest.width * 1.15);
  const hovered = await pillLook(person);
  expect(hovered.animation).toBe('none');
  expect(hovered.background).toBe('rgba(0, 0, 0, 0)');

  await page.mouse.move(0, 0);
  await expect.poll(async () => (await pillLook(person)).width).toBeCloseTo(rest.width, 0);

  // The keyboard: the same growth, and a ring on the pill rather than a box across the mark.
  await person.focus();
  await page.keyboard.press('Shift+Tab');
  await page.keyboard.press('Tab');
  await expect(person).toBeFocused();
  await expect.poll(async () => (await pillLook(person)).width).toBeGreaterThan(rest.width * 1.15);
  expect((await pillLook(person)).outline).toBe('none');
});

test('with reduced motion a pill and a picture change size in one step', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  await person.hover();
  const look = await pillLook(person);
  expect(look.transition).toBe('0s');
  expect(look.width).toBeGreaterThan(32 * 1.15);
  const thumb = page.getByTestId('event-thumb').first();
  await expect(thumb).toBeVisible();
  expect(await thumb.evaluate((node) => getComputedStyle(node).transitionDuration)).toBe('0s');
});

test('hovering a picture in the strip grows it to look closer, away from the scale, and back', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const thumb = page.getByTestId('event-thumb').first();
  await expect(thumb).toBeVisible();
  const scale = await boxOf(page.getByRole('slider', { name: 'Time on the scale' }));
  const rest = await boxOf(thumb);
  await thumb.hover();
  await expect.poll(async () => (await boxOf(thumb)).width).toBeGreaterThan(rest.width * 1.6);
  const grown = await boxOf(thumb);
  // It grows away from the scale and stays on the screen.
  expect(grown.x).toBeGreaterThanOrEqual(scale.x + scale.width);
  expect(grown.y).toBeGreaterThanOrEqual(0);
  const view = page.viewportSize();
  expect(grown.y + grown.height).toBeLessThanOrEqual(view?.height ?? 0);
  // Over the page beside it: the picture is what is under its middle.
  const middle = await page.evaluate(
    ({ x, y }) => document.elementFromPoint(x, y)?.closest('[data-testid="event-thumb"]') !== null,
    { x: grown.x + grown.width * 0.8, y: grown.y + grown.height / 2 },
  );
  expect(middle).toBe(true);
  await page.mouse.move(0, 0);
  await expect.poll(async () => (await boxOf(thumb)).width).toBeCloseTo(rest.width, 0);
});

test.describe('at 360 px, a phone held upright', () => {
  test.use({ viewport: { width: 360, height: 780 } });

  test('the pictures are open to the right of the standing scale, each with its plain line', async ({
    page,
  }) => {
    await page.goto('./#/live/gate');
    const slider = page.getByRole('slider', { name: 'Time on the scale' });
    await expect(slider).toHaveAttribute('aria-orientation', 'vertical');
    // Always open on a phone held upright: its standing scroller has no header row, so no toggle.
    const strip = page.getByRole('group', { name: 'Event pictures' });
    await expect(strip).toBeVisible();
    await expect(page.getByRole('button', { name: /event pictures$/ })).toHaveCount(0);
    await expect(strip.getByTestId('event-thumb').first()).toBeVisible();
    const scale = await boxOf(slider);
    const thumbs = strip.getByTestId('event-thumb');
    const count = await thumbs.count();
    await expect(strip.getByTestId('event-connector')).toHaveCount(count);
    for (let i = 0; i < count; i += 1) {
      const thumb = await boxOf(thumbs.nth(i));
      expect(thumb.x).toBeGreaterThanOrEqual(scale.x + scale.width - 1);
      expect(thumb.x + thumb.width).toBeLessThanOrEqual(360);
    }
    await expectNoSidewaysScroll(page, 'one camera with the event pictures, standing');
  });
});

test.describe('at 600 px, the narrowest upright tablet: the scale stands under the picture', () => {
  test.use({ viewport: { width: 600, height: 960 } });

  test('the strip right of the standing scale fits without a sideways scroll', async ({ page }) => {
    await page.goto('./#/live/gate');
    // The scale stands up at every width, its pictures always open.
    await expect(page.getByRole('slider', { name: 'Time on the scale' })).toHaveAttribute(
      'aria-orientation',
      'vertical',
    );
    await expect(page.getByRole('button', { name: /event pictures/ })).toHaveCount(0);
    const strip = page.getByRole('group', { name: 'Event pictures' });
    await expect(strip).toBeVisible();
    await expect(strip.getByTestId('event-thumb').first()).toBeVisible();
    const box = await strip.boundingBox();
    expect(box && box.x).toBeGreaterThanOrEqual(0);
    expect(box && box.x + box.width).toBeLessThanOrEqual(600);
    // Right of the scale, each picture with its plain line across from its mark.
    const scale = await boxOf(page.getByRole('slider', { name: 'Time on the scale' }));
    const thumbs = strip.getByTestId('event-thumb');
    const count = await thumbs.count();
    await expect(strip.getByTestId('event-connector')).toHaveCount(count);
    for (let i = 0; i < count; i += 1) {
      const thumb = await boxOf(thumbs.nth(i));
      expect(thumb.x).toBeGreaterThanOrEqual(scale.x + scale.width);
      // The line has a box of its own, from the strip's edge across to the picture's.
      const line = await boxOf(strip.getByTestId('event-connector').nth(i));
      expect(line.width).toBeGreaterThan(0);
      expect(line.height).toBeGreaterThan(0);
      expect(Math.abs(line.x + line.width - thumb.x)).toBeLessThanOrEqual(1);
    }
    await expectNoSidewaysScroll(page, 'one camera with the event pictures');
  });
});

/**
 * The time chips of the stills on the page, each against the boxes beside it on the same picture:
 * the kind and the confidence of a card. None may cross another, and each stays on its picture.
 */
async function chipClashes(page: Page) {
  return page.evaluate(() => {
    const crosses = (a: DOMRect, b: DOMRect) =>
      a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom;
    const inside = (a: DOMRect, b: DOMRect) =>
      a.left >= b.left - 0.5 &&
      a.right <= b.right + 0.5 &&
      a.top >= b.top - 0.5 &&
      a.bottom <= b.bottom + 0.5;
    const chips = [...document.querySelectorAll<HTMLElement>('[data-still-caption]')];
    const clashes: string[] = [];
    for (const chip of chips) {
      const box = chip.getBoundingClientRect();
      const picture = chip.closest('[data-still]')?.getBoundingClientRect();
      if (picture && !inside(box, picture)) clashes.push(`${chip.title}: off its picture`);
      const others = chip
        .closest('li')
        ?.querySelectorAll<HTMLElement>(
          '[class*="cardKind"]:not([class*="cardKindWord"]), [class*="cardConfidence"]',
        );
      for (const other of others ?? []) {
        if (crosses(box, other.getBoundingClientRect())) {
          clashes.push(`${chip.title}: over "${other.textContent}"`);
        }
      }
    }
    return { chips: chips.length, clashes };
  });
}

async function openSearch(page: Page, width: number, height: number) {
  await page.setViewportSize({ width, height });
  await page.clock.setFixedTime(new Date('2026-10-24T12:00:00Z'));
  await page.goto('./#/search');
  const region = page.getByRole('region', { name: 'Events' });
  await expectLoaded(region.locator('[data-still="picture"] img').first());
  await expect(region.locator('[data-still-caption]').first()).toBeVisible();
  return region;
}

for (const width of [768, 1024]) {
  test(`at ${String(width)} px the time chip of a card never covers its kind or its confidence`, async ({
    page,
  }) => {
    const region = await openSearch(page, width, 900);
    // The cards are narrow: the Events page's results column beside the player.
    const card = await region.locator('section[aria-label] > ul > li').first().boundingBox();
    expect(card?.width ?? 0).toBeLessThan(340);
    const { chips, clashes } = await chipClashes(page);
    expect(chips).toBeGreaterThan(0);
    expect(clashes).toEqual([]);
    // Some card holds all three: the kind, the time and the confidence.
    await expect(
      region.locator('li:has([data-still-caption]):has([class*="cardConfidence"])').first(),
    ).toBeVisible();
    // The chip names its whole sentence, and shows the time alone.
    const chip = region.locator('[data-still-caption]').first();
    await expect(chip).toHaveAttribute('title', /^Picture from /);
    await expect(chip.locator('[aria-hidden="true"]')).toHaveText(/^\d{1,2}:\d{2}:\d{2}/);
  });
}

/** How many pictures on the page show no time chip: every picture has one. */
async function picturesWithoutChip(page: Page) {
  return page.evaluate(
    () =>
      [...document.querySelectorAll('[data-still="picture"]')].filter(
        (picture) => picture.querySelector('[data-still-caption]') === null,
      ).length,
  );
}

for (const { width, height, what } of [
  { width: 1280, height: 800, what: 'card of the grid' },
  { width: 375, height: 812, what: 'row of the phone' },
]) {
  test(`at ${String(width)} px every ${what} with a picture shows its time, clear of the rest`, async ({
    page,
  }) => {
    const region = await openSearch(page, width, height);
    // Every picture that loaded so far, scrolled to the end of what is shown.
    await expect.poll(() => picturesWithoutChip(page)).toBe(0);
    const pictures = await region.locator('[data-still="picture"]').count();
    expect(pictures).toBeGreaterThan(1);
    const { chips, clashes } = await chipClashes(page);
    expect(chips).toBe(pictures);
    expect(clashes).toEqual([]);
    // Every time is whole, never cut short to fit.
    const cut = await page.evaluate(() =>
      [...document.querySelectorAll<HTMLElement>('[data-still-caption] [class*="stillTimeWords"]')]
        .filter((words) => words.scrollWidth > words.clientWidth)
        .map((words) => words.textContent),
    );
    expect(cut).toEqual([]);
    // A picture of its own moment shows its time, unmarked.
    const plain = region.locator('[data-still-caption]:not([data-still-off])').first();
    await expect(plain).toHaveAttribute('title', /^Picture from \d{1,2}:\d{2}:\d{2}[^,]*$/);
    // One of another moment: the same chip, the event's time with no mark, and
    // how far from the event only in words.
    const off = region.locator('[data-still-caption][data-still-off]').first();
    await expect(off).toHaveAttribute(
      'title',
      /, (\d+ sec (before|after) the event|at the start of the event)$/,
    );
    await expect(off.locator('svg')).toHaveCount(0);
    await expectNoSidewaysScroll(page, `search results at ${String(width)} px`);
  });
}

test('at 360 px the time chip of a row stays on its picture', async ({ page }) => {
  await openSearch(page, 360, 780);
  const { chips, clashes } = await chipClashes(page);
  expect(chips).toBeGreaterThan(0);
  expect(clashes).toEqual([]);
  await expectNoSidewaysScroll(page, 'search results with time chips');
});
