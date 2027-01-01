import type { Locator, Page } from '@playwright/test';
import { fontsReady } from './boxes';
import { expect, test } from './fixtures';
import { hitArea } from './hitArea';
import { expectNoSidewaysScroll } from './layout';

/*
 * The small controls inside shared components, under a finger (projects `mobile` and `tablet`): a
 * chip's remove button, the control that adds another, a row's links, a tab. Each is a finger's
 * target by itself on every screen that has it, and none lies over words or over another target.
 */

const TARGET = 44;
/** A chip's height (`--size-chip`). */
const CHIP = 24;
const LONG = 'The far end of the garden behind the old greenhouse, by the gate to the lane';
const CAMERAS = ['front-garden', 'gate', 'yard', 'shed-roof', 'dock', 'porch'];

/** The narrowest phone the app supports; a tablet keeps its own size. */
test.beforeEach(async ({ page }) => {
  const size = page.viewportSize();
  if (size !== null && size.width < 600) await page.setViewportSize({ width: 375, height: 812 });
});

/** Names one chip longer than its line: no camera of the mock is called that much. */
async function nameLong(chip: Locator) {
  await chip.evaluate((item, name) => {
    const words = item.querySelector('[title]');
    if (words === null) throw new Error('The chip has no words.');
    words.textContent = name;
  }, LONG);
}

/** Every chip's words are free from end to end, and its remove button is a finger's target. */
async function expectChipsUnderAFinger(list: Locator, count: number) {
  const chips = list.getByRole('listitem');
  await expect(chips).toHaveCount(count);
  for (const chip of await chips.all()) {
    const remove = chip.getByRole('button', { name: /^Remove / });
    const name = (await remove.getAttribute('aria-label')) ?? '';
    // Only what a finger finds grows: drawn, it stays inside the chip's own height.
    const drawn = await remove.boundingBox();
    expect(drawn?.height, `${name}: drawn higher than the chip`).toBeLessThanOrEqual(CHIP);
    expect(drawn?.width, `${name}: drawn wider than the chip is high`).toBeLessThanOrEqual(CHIP);
    const reach = await hitArea(remove);
    expect(reach.width, `${name}: too narrow`).toBeGreaterThanOrEqual(TARGET);
    expect(reach.height, `${name}: too short`).toBeGreaterThanOrEqual(TARGET);
    expect(reach.corners, `${name}: something lies over a corner of it`).toBe(true);
    const covered = await chip.evaluate((item) => {
      const words = item.querySelector('[title]');
      if (words === null) return 'no words';
      const box = words.getBoundingClientRect();
      for (let x = box.left + 1; x < box.right - 1; x += 2) {
        for (const y of [box.top + 1, (box.top + box.bottom) / 2, box.bottom - 1]) {
          const at = document.elementFromPoint(x, y);
          if (at !== words) return at?.getAttribute('aria-label') ?? at?.tagName ?? 'nothing';
        }
      }
      return null;
    });
    expect(covered, `${name}: what lies over the chip's words`).toBeNull();
  }
}

/** The select is as high as any control here, and its words are whole or end in an ellipsis. */
async function expectSelectWhole(select: Locator) {
  const reach = await hitArea(select);
  expect(reach.height, 'the list that adds one is too short').toBeGreaterThanOrEqual(TARGET);
  const sizes = await select.evaluate((trigger) => {
    const probe = document.createElement('div');
    probe.style.height = 'var(--size-control)';
    document.body.append(probe);
    const control = probe.getBoundingClientRect().height;
    probe.remove();
    const field = trigger.parentElement?.getBoundingClientRect();
    const own = trigger.getBoundingClientRect();
    const words = trigger.querySelector('span');
    const style = words === null ? null : getComputedStyle(words);
    return {
      control,
      trigger: own.height,
      inside: field !== undefined && own.top >= field.top - 0.5 && own.bottom <= field.bottom + 0.5,
      whole:
        words !== null &&
        words.scrollHeight <= words.clientHeight &&
        (words.scrollWidth <= words.clientWidth || style?.textOverflow === 'ellipsis'),
    };
  });
  expect(sizes.trigger, 'the height of a control').toBe(sizes.control);
  expect(sizes.inside, 'the button stays inside its field').toBe(true);
  expect(sizes.whole, 'its words are cut').toBe(true);
}

/** The cameras Ben may watch: only some of them. */
async function openScope(page: Page) {
  await page.goto('./?varied=1#/settings/users');
  await page.getByRole('button', { name: /^Ben/ }).click();
  const scope = page
    .getByRole('form', { name: 'User Ben' })
    .getByRole('group', { name: 'Cameras they may watch' });
  await expect(scope.getByRole('listitem').first()).toBeVisible();
  return scope;
}

async function chooseCameras(page: Page, scope: Locator, count: number) {
  const chips = scope.getByRole('listitem');
  for (let have = await chips.count(); have < count; have++) {
    await scope.getByRole('combobox').click();
    await page.getByRole('option').nth(1).click();
    await expect(chips).toHaveCount(have + 1);
  }
}

test('the cameras of a user: each × is a finger’s target beside its words', async ({ page }) => {
  const scope = await openScope(page);
  await chooseCameras(page, scope, 6);
  await fontsReady(page);
  await expectChipsUnderAFinger(scope.getByRole('list'), 6);
  await expectNoSidewaysScroll(page, 'a user with six cameras');

  await nameLong(scope.getByRole('listitem').nth(2));
  await expectChipsUnderAFinger(scope.getByRole('list'), 6);
  await expectNoSidewaysScroll(page, 'a user with a long camera name');

  await scope
    .getByRole('button', { name: /^Remove / })
    .first()
    .tap();
  await expect(scope.getByRole('listitem')).toHaveCount(5);
});

test('the list that adds a camera is as high as any control, its words whole', async ({ page }) => {
  const scope = await openScope(page);
  await fontsReady(page);
  await expectSelectWhole(scope.getByRole('combobox'));
});

test('the filters in force over the events: each × is a finger’s target beside its words', async ({
  page,
}) => {
  const cameras = CAMERAS.map((id) => `camera=${id}`).join('&');
  await page.goto(`./?varied=1#/events?show=all&range=24h&${cameras}`);
  const list = page.getByRole('list', { name: 'Active filters' });
  await expect(list).toBeVisible();
  await fontsReady(page);
  await expectChipsUnderAFinger(list, CAMERAS.length);
  await nameLong(list.getByRole('listitem').nth(2));
  await expectChipsUnderAFinger(list, CAMERAS.length);
  await expectNoSidewaysScroll(page, 'the events with six filters');
});

test('the words a module takes from a description: each × is a finger’s target with nothing done by the module', async ({
  page,
}) => {
  const words = 'red jacket yesterday Front garden by the old gate Yard Porch Shed roof Dock';
  await page.goto(
    `./?varied=1&modules=smart_search#/events?show=all&describe=${encodeURIComponent(words)}`,
  );
  const list = page.getByRole('list', { name: 'Taken from your description' });
  await expect(list).toBeVisible();
  await fontsReady(page);
  await expectChipsUnderAFinger(list, 6);
  await nameLong(list.getByRole('listitem').nth(2));
  await expectChipsUnderAFinger(list, 6);
  await expectNoSidewaysScroll(page, 'a description with six chips');
});

test('the plates of a vehicle: a plate’s × and the field that takes another are each a finger’s target', async ({
  page,
}) => {
  await page.goto('./?modules=plates#/plates/vehicles');
  await page.getByRole('button', { name: 'New vehicle' }).click();
  const field = page.getByRole('textbox', { name: 'Plates' });
  const empty = await field.evaluate((input) => input.parentElement?.offsetHeight);
  for (const plate of ['AB1001', 'AB1002', 'AB1003', 'AB1004', 'AB1005', 'AB1006']) {
    await field.fill(plate);
    await field.press('Enter');
    if (plate === 'AB1001') {
      // The field does not grow under the finger when its first plate comes.
      expect(await field.evaluate((input) => input.parentElement?.offsetHeight)).toBe(empty);
    }
  }
  const removes = page.getByRole('button', { name: /^Remove AB/ });
  await expect(removes).toHaveCount(6);
  for (const control of [...(await removes.all()), field]) {
    const reach = await hitArea(control);
    expect(reach.height).toBeGreaterThanOrEqual(TARGET);
    expect(reach.width).toBeGreaterThanOrEqual(TARGET);
    expect(reach.corners).toBe(true);
  }
  await expectNoSidewaysScroll(page, 'a vehicle with six plates');
});

test('the links of a row of actions are each as tall as a finger, and so are the tabs of a bar', async ({
  page,
}) => {
  await page.goto('./#/devices/gate');
  const links = page.getByRole('group', { name: /^Actions for / }).locator('a, button');
  await expect(links.first()).toBeVisible();
  for (const link of await links.all()) {
    const reach = await hitArea(link);
    expect(reach.height, (await link.textContent()) ?? '').toBeGreaterThanOrEqual(TARGET);
    expect(reach.corners).toBe(true);
  }
  await expectNoSidewaysScroll(page, 'a camera');

  await page.goto('./#/logs');
  const tabs = page.getByRole('tab');
  await expect(tabs).toHaveCount(2);
  for (const tab of await tabs.all()) {
    const reach = await hitArea(tab);
    expect(reach.height, (await tab.textContent()) ?? '').toBeGreaterThanOrEqual(TARGET);
  }
});
