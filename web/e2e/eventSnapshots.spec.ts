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
  const region = page.getByRole('region', { name: 'Search' });
  const pictures = region.locator('[data-still="picture"] img');
  await expectLoaded(pictures.first());
  await expect(pictures.first()).toHaveAttribute('src', /^blob:/);
  await expect(pictures.first()).toHaveAttribute('alt', / at /);
});

test('hovering a timeline mark shows its picture, and expanding shows the strip', async ({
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

  const scale = page.getByRole('slider', { name: 'Time on the scale' });
  const before = await scale.boundingBox();
  await page.getByRole('button', { name: 'Show event pictures' }).click();
  const strip = page.getByRole('group', { name: 'Event pictures' });
  await expect(strip).toBeVisible();
  await expectLoaded(strip.locator('img').first());
  // The strip lies beside the scale and takes nothing of its length.
  const after = await scale.boundingBox();
  expect(after?.height).toBe(before?.height);
  // Remembered by this browser.
  await page.reload();
  await expect(page.getByRole('group', { name: 'Event pictures' })).toBeVisible();
  await page.getByRole('button', { name: 'Hide event pictures' }).click();
  await expect(page.getByRole('group', { name: 'Event pictures' })).toHaveCount(0);
});

type Box = { x: number; y: number; width: number; height: number };
const boxOf = async (locator: Locator): Promise<Box> => {
  const box = await locator.boundingBox();
  if (!box) throw new Error('not on screen');
  return box;
};

test('the open strip lies right of the scale, each picture joined to its mark by a line with its icon', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  await expect(page.getByRole('button', { name: /^Person, Camera,/ })).toBeVisible();
  await page.getByRole('button', { name: 'Show event pictures' }).click();
  const strip = page.getByRole('group', { name: 'Event pictures' });
  const thumbs = strip.getByTestId('event-thumb');
  await expect(thumbs.first()).toBeVisible();
  const count = await thumbs.count();
  await expect(strip.getByTestId('event-connector')).toHaveCount(count);
  const icons = strip.getByTestId('event-connector-icon');
  await expect(icons).toHaveCount(count);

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
    const icon = await boxOf(icons.nth(i));
    // The picture is right of the scale; its icon is between the two.
    expect(thumb.x).toBeGreaterThanOrEqual(right);
    expect(icon.x).toBeGreaterThanOrEqual(right);
    expect(icon.x + icon.width).toBeLessThanOrEqual(thumb.x);
    await expect(icons.nth(i).locator('svg')).toBeVisible();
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

/** Whether two boxes share any area. */
const overlaps = (a: Box, b: Box) =>
  a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;

/**
 * The lit icon's painted area: its box and its ring (`box-shadow` spread), and the mark's own
 * background and outline, which must stay clear so as not to cut the line.
 */
async function litLook(mark: Locator) {
  return mark.evaluate((button) => {
    const icon = button.querySelector('[data-testid="event-mark-icon"]');
    if (!(icon instanceof HTMLElement)) throw new Error('no icon');
    const style = getComputedStyle(icon);
    // "rgb(…) 0px 0px 0px 1.5px": the last length is the ring's spread.
    const spread = Number(/(\d+(?:\.\d+)?)px\s*$/.exec(style.boxShadow)?.[1] ?? 0);
    const rect = icon.getBoundingClientRect();
    const own = getComputedStyle(button);
    return {
      lit: button.hasAttribute('data-lit'),
      ring: style.boxShadow,
      animation: style.animationName,
      painted: {
        x: rect.x - spread,
        y: rect.y - spread,
        width: rect.width + 2 * spread,
        height: rect.height + 2 * spread,
      },
      background: own.backgroundColor,
      outline: own.outlineStyle,
    };
  });
}

test('hovering or focusing a mark lights its icon and draws nothing across the recorded line', async ({
  page,
}) => {
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  await expect(person).toBeVisible();
  await expect(page.getByTestId('track').first()).toBeVisible();

  await person.hover();
  await expect(person).toHaveAttribute('data-lit', '');
  // Past the pulse: the lit look at rest.
  await page.waitForTimeout(300);
  const hovered = await litLook(person);
  expect(hovered.ring).not.toBe('none');
  expect(hovered.background).toBe('rgba(0, 0, 0, 0)');
  const bars = await page.getByTestId('track').evaluateAll((all) =>
    all.map((bar) => {
      const rect = bar.getBoundingClientRect();
      return { x: rect.x, y: rect.y, width: rect.width, height: rect.height };
    }),
  );
  expect(bars.length).toBeGreaterThan(0);
  for (const bar of bars) expect(overlaps(hovered.painted, bar)).toBe(false);

  // The keyboard: the ring is on the icon, not a box across the mark.
  await page.mouse.move(0, 0);
  await expect(person).not.toHaveAttribute('data-lit');
  await person.focus();
  await page.keyboard.press('Shift+Tab');
  await page.keyboard.press('Tab');
  await expect(person).toBeFocused();
  await expect(person).toHaveAttribute('data-lit', '');
  const focused = await litLook(person);
  expect(focused.outline).toBe('none');
  expect(focused.ring).not.toBe('none');
  for (const bar of bars) expect(overlaps(focused.painted, bar)).toBe(false);
});

test('with reduced motion the lit icon does not pulse', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('./#/live/gate');
  const person = page.getByRole('button', { name: /^Person, Camera,/ });
  await person.hover();
  await expect(person).toHaveAttribute('data-lit', '');
  const look = await litLook(person);
  expect(look.animation).toBe('none');
  expect(look.ring).not.toBe('none');
});

test.describe('at 360 px', () => {
  test.use({ viewport: { width: 360, height: 780 } });

  test('the strip under the scale on its side fits without a sideways scroll', async ({ page }) => {
    await page.goto('./#/live/gate');
    await expect(page.getByRole('slider', { name: 'Time on the scale' })).toHaveAttribute(
      'aria-orientation',
      'horizontal',
    );
    await page.getByRole('button', { name: 'Show event pictures' }).click();
    const strip = page.getByRole('group', { name: 'Event pictures' });
    await expect(strip).toBeVisible();
    await expect(strip.getByTestId('event-thumb').first()).toBeVisible();
    const box = await strip.boundingBox();
    expect(box && box.x).toBeGreaterThanOrEqual(0);
    expect(box && box.x + box.width).toBeLessThanOrEqual(360);
    // Under the scale, each picture with its line up to its mark and its icon between.
    const scale = await boxOf(page.getByRole('slider', { name: 'Time on the scale' }));
    const thumbs = strip.getByTestId('event-thumb');
    const icons = strip.getByTestId('event-connector-icon');
    const count = await thumbs.count();
    await expect(strip.getByTestId('event-connector')).toHaveCount(count);
    await expect(icons).toHaveCount(count);
    for (let i = 0; i < count; i += 1) {
      const thumb = await boxOf(thumbs.nth(i));
      const icon = await boxOf(icons.nth(i));
      expect(thumb.y).toBeGreaterThanOrEqual(scale.y + scale.height);
      expect(icon.y).toBeGreaterThanOrEqual(scale.y + scale.height);
      expect(icon.y + icon.height).toBeLessThanOrEqual(thumb.y);
      // The line has a box of its own, from the scale's edge down to the picture's.
      const line = await boxOf(strip.getByTestId('event-connector').nth(i));
      expect(line.width).toBeGreaterThan(0);
      expect(line.height).toBeGreaterThan(0);
      expect(Math.abs(line.y - (scale.y + scale.height))).toBeLessThanOrEqual(1);
      expect(Math.abs(line.y + line.height - thumb.y)).toBeLessThanOrEqual(1);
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
  const region = page.getByRole('region', { name: 'Search' });
  await expectLoaded(region.locator('[data-still="picture"] img').first());
  await expect(region.locator('[data-still-caption]').first()).toBeVisible();
  return region;
}

for (const width of [768, 1024]) {
  test(`at ${String(width)} px the time chip of a card never covers its kind or its confidence`, async ({
    page,
  }) => {
    const region = await openSearch(page, width, 900);
    // The cards are about the narrowest the grid makes them.
    const card = await region.locator('section[aria-label] > ul > li').first().boundingBox();
    expect(card?.width ?? 0).toBeLessThan(260);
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

test('at 360 px the time chip of a row stays on its picture', async ({ page }) => {
  await openSearch(page, 360, 780);
  const { chips, clashes } = await chipClashes(page);
  expect(chips).toBeGreaterThan(0);
  expect(clashes).toEqual([]);
  await expectNoSidewaysScroll(page, 'search results with time chips');
});
