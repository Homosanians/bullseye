import type { Locator, Page } from '@playwright/test';
import { fontsReady } from './boxes';
import { expect, test } from './fixtures';
import { hitArea } from './hitArea';
import { boxOf, expectNoSidewaysScroll } from './layout';

/*
 * The small controls inside shared components, under a finger (projects `mobile` and `tablet`): a
 * chip's remove button, the control that adds another, a row's links, a tab. Each is a finger's
 * target by itself on every screen that has it, and none lies over words or over another target.
 */

const TARGET = 44;
/** A chip with a remove button on touch (`--size-chip-control`), and the gap between two of them. */
const CHIP = 36;
const GAP = 8;
/** A line of text (`--line-height-md`): a row of links is no higher. */
const LINE = 20;
const LONG = 'The far end of the garden behind the old greenhouse, by the gate to the lane';
const CAMERAS = ['front-garden', 'gate', 'yard', 'shed-roof', 'dock', 'porch'];

/** The narrowest phone the app supports; a tablet keeps its own size. */
test.beforeEach(async ({ page }) => {
  const size = page.viewportSize();
  if (size !== null && size.width < 600) await page.setViewportSize({ width: 375, height: 812 });
});

/** Gives one chip other words, by default longer than its line: no camera of the mock is called that much. */
async function nameChip(chip: Locator, words = LONG) {
  await chip.evaluate((item, name) => {
    const words = item.querySelector('[title]');
    if (words === null) throw new Error('The chip has no words.');
    words.textContent = name;
  }, words);
}

/** The chip is one of touch, and its remove button lies inside it: no empty room is kept beside it. */
async function expectButtonInsideChip(remove: Locator) {
  const name = (await remove.getAttribute('aria-label')) ?? '';
  const reach = await hitArea(remove);
  // Read at one moment: a page still filling moves both.
  const drawn = await remove.evaluate((button) => {
    const box = button.getBoundingClientRect();
    const chip = (button.parentElement ?? button).getBoundingClientRect();
    return {
      height: chip.height,
      over: chip.top - box.top,
      under: box.bottom - chip.bottom,
      past: box.right - chip.right,
      middle: box.left + box.width / 2 - chip.left,
      width: chip.width,
    };
  });
  expect(drawn.height, `${name}: the chip's height`).toBeCloseTo(CHIP, 0);
  expect(drawn.over, `${name}: drawn over the chip`).toBeLessThanOrEqual(0.5);
  expect(drawn.under, `${name}: drawn under the chip`).toBeLessThanOrEqual(0.5);
  expect(drawn.past, `${name}: drawn past the chip's end`).toBeLessThanOrEqual(0.5);
  // Half its target to the right of the cross: no more than the chip itself has there.
  expect(reach.width / 2, `${name}: its target passes the chip's end`).toBeLessThanOrEqual(
    drawn.width - drawn.middle + 1,
  );
}

/** Chips of one list stand together: the same small gap beside and under each. */
async function expectChipsTogether(removes: Locator) {
  const boxes = await removes.evaluateAll((buttons) =>
    buttons.map((button) => {
      const box = (button.parentElement ?? button).getBoundingClientRect();
      return { left: box.left, right: box.right, top: box.top, bottom: box.bottom };
    }),
  );
  for (const [at, box] of boxes.entries()) {
    const last = boxes[at - 1];
    if (last === undefined) continue;
    const gap = Math.abs(box.top - last.top) < 1 ? box.left - last.right : box.top - last.bottom;
    expect(gap, `between chip ${String(at)} and the next`).toBeCloseTo(GAP, 0);
  }
}

/** Every chip's words are free from end to end, and its remove button is a finger's target. */
async function expectChipsUnderAFinger(list: Locator, count: number) {
  const chips = list.getByRole('listitem');
  await expect(chips).toHaveCount(count);
  for (const chip of await chips.all()) {
    const remove = chip.getByRole('button', { name: /^Remove / });
    const name = (await remove.getAttribute('aria-label')) ?? '';
    await expectButtonInsideChip(remove);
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
  await expectChipsTogether(list.getByRole('button', { name: /^Remove / }));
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

  await nameChip(scope.getByRole('listitem').nth(2));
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
  await nameChip(list.getByRole('listitem').nth(2));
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
  await nameChip(list.getByRole('listitem').nth(2));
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
  // As high as the name's field over it: one control.
  expect(empty).toBe(TARGET);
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
  await expectChipsTogether(removes);
  for (const control of [...(await removes.all()), field]) {
    const reach = await hitArea(control);
    expect(reach.height).toBeGreaterThanOrEqual(TARGET);
    expect(reach.width).toBeGreaterThanOrEqual(TARGET);
    expect(reach.corners).toBe(true);
  }
  await expectNoSidewaysScroll(page, 'a vehicle with six plates');
});

test('the chip that clears the System table stands at its card’s edge', async ({ page }) => {
  await page.goto('./#/system');
  await page.getByRole('button', { name: 'Show the cameras' }).first().click();
  const remove = page.getByRole('button', { name: /^Remove Recording/ });
  await expect(remove).toBeVisible();
  await fontsReady(page);
  await expectButtonInsideChip(remove);
  const reach = await hitArea(remove);
  expect(reach.width).toBeGreaterThanOrEqual(TARGET);
  expect(reach.height).toBeGreaterThanOrEqual(TARGET);
  const room = await remove.evaluate((button) => {
    const chip = button.parentElement;
    const head = chip?.parentElement?.closest('header, div');
    let card: Element | null | undefined = head;
    while (card && parseFloat(getComputedStyle(card).borderRightWidth) === 0) {
      card = card.parentElement;
    }
    if (!chip || !card) return null;
    return card.getBoundingClientRect().right - chip.getBoundingClientRect().right;
  });
  // The card's padding and its hairline: nothing kept free beside the chip.
  expect(room).toBeLessThanOrEqual(17);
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

test('the links on a vehicle’s, a person’s and a list’s card are each as tall as a finger', async ({
  page,
}) => {
  const tall = async (names: RegExp[]) => {
    for (const name of names) {
      const link = page.getByRole('button', { name }).first();
      await expect(link).toBeVisible();
      const reach = await hitArea(link);
      expect(reach.height, `${String(name)}: too short`).toBeGreaterThanOrEqual(TARGET);
    }
  };
  await page.goto('./?modules=plates#/plates/vehicles');
  await tall([/^Edit$/, /^Delete$/, /^New filter for /]);
  await page.goto('./?modules=plates#/plates/lists');
  await tall([/^Remove .* from the list$/, /^Add a plate$/]);
  await page.goto('./?modules=faces#/faces');
  await page
    .getByRole('button', { name: /^Person A/ })
    .first()
    .click();
  await tall([/^New filter for /, /^Select$/, /^Change$/, /^Delete$/]);
});

test('a person’s Remove for the samples picked is as tall as a finger', async ({ page }) => {
  await page.goto('./?modules=faces#/faces');
  await page
    .getByRole('button', { name: /^Person A/ })
    .first()
    .click();
  await page.getByRole('button', { name: 'Select', exact: true }).click();
  await page
    .getByRole('checkbox', { name: /^Sample of Person A/ })
    .first()
    .check();
  const reach = await hitArea(page.getByRole('button', { name: /^Remove 1/ }));
  expect(reach.height).toBeGreaterThanOrEqual(TARGET);
});

test('Edit and Remove of a plate format stand at the end of its row, also under a long name', async ({
  page,
}) => {
  await page.goto('./?modules=plates&ownFormats=1#/settings/intelligence');
  await page.getByRole('tab', { name: /plates/i }).click();
  const removes = page.getByRole('button', { name: /^Remove (Vans|Yard)/ });
  await expect(removes).toHaveCount(2);
  for (const remove of await removes.all()) {
    const link = await boxOf(remove);
    const row = await boxOf(remove.locator('xpath=ancestor::li[1]'));
    expect(link.x + link.width).toBeCloseTo(row.x + row.width, 0);
  }
  await expectNoSidewaysScroll(page, 'plate formats with a long name');
});

test('a vehicle with a long name keeps Edit and Delete on one line', async ({ page }) => {
  await page.goto('./?modules=plates#/plates/vehicles');
  await page.getByRole('button', { name: 'Edit', exact: true }).click();
  await page.getByRole('textbox', { name: 'Name' }).fill(LONG.slice(0, 60));
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('heading', { name: LONG.slice(0, 60).trim() })).toBeVisible();
  const edit = await boxOf(page.getByRole('button', { name: 'Edit', exact: true }));
  const remove = await boxOf(page.getByRole('button', { name: 'Delete', exact: true }));
  expect(edit.y).toBeCloseTo(remove.y, 0);
  await expectNoSidewaysScroll(page, 'a vehicle with a long name');
});

test('a chip stands in the middle of its line beside a taller one', async ({ page }) => {
  await page.goto('./?modules=smart_search#/events?show=detections&similar=ss-object-1');
  const list = page.getByRole('list', { name: 'Searching by example' });
  await expect(list).toBeVisible();
  // Short enough that both stand on one line of a phone.
  await nameChip(list.getByRole('listitem').first(), 'Person');
  const middles = await list.getByRole('listitem').evaluateAll((items) =>
    items.map((item) => {
      const box = (item.firstElementChild ?? item).getBoundingClientRect();
      return box.top + box.height / 2;
    }),
  );
  expect(middles).toHaveLength(2);
  expect(middles[0]).toBeCloseTo(middles[1] ?? 0, 0);
});

const LINK_ROW = 'div[class*="_links_"]:has(> span[class*="_item_"])';

/**
 * The rows of links on the screen (`ActionLinks`). A row names itself only where its links need it,
 * so it is found by the component's own classes. Under an open panel or dialog nothing can be pressed.
 */
async function linkRows(page: Page) {
  const over = page.getByRole('dialog');
  return ((await over.count()) > 0 ? over : page.locator('body')).locator(LINK_ROW);
}

/**
 * What a link's target lies over that is another control's: the link is lifted away and the screen
 * asked what is under its 44 px of height and under the width its `::after` takes. Words and air
 * are free to be covered.
 */
async function controlsUnder(link: Locator) {
  await link.evaluate((element) => {
    element.scrollIntoView({ block: 'center' });
  });
  return link.evaluate((element, target) => {
    const box = element.getBoundingClientRect();
    const top = box.top + Math.min(0, (box.height - target) / 2);
    const bottom = box.bottom - Math.min(0, (box.height - target) / 2);
    const after = getComputedStyle(element, '::after');
    const left = box.left + Math.min(0, parseFloat(after.left) || 0);
    const right = box.right - Math.min(0, parseFloat(after.right) || 0);
    element.style.pointerEvents = 'none';
    const found = new Set<string>();
    // 1 px in: two targets that touch share that edge on a screen of two dots to the pixel.
    for (let y = top + 1; y <= bottom - 1; y += 1) {
      for (let x = left + 1; x <= right - 1; x += 1) {
        const control = document
          .elementFromPoint(x, y)
          ?.closest('a, button, input, select, textarea, label, [role], [tabindex]');
        if (!control || control.contains(element)) continue;
        if (!control.matches('a, button, input, select, textarea, label, [tabindex]')) continue;
        found.add((control.getAttribute('aria-label') ?? control.textContent).trim().slice(0, 40));
      }
    }
    element.style.pointerEvents = '';
    return [...found];
  }, TARGET);
}

/** Opens the tab of this name in the panel or the page. */
const openTab = (name: string | RegExp) => async (page: Page) => {
  await page.getByRole('tab', { name }).first().click();
};

const LINK_PLACES: {
  where: string;
  address: string;
  opens?: (page: Page) => Promise<void>;
}[] = [
  { where: 'a camera', address: './#/devices/gate' },
  {
    where: 'a camera that follows',
    address: './?autotrack=on&detection=off#/devices/yard',
    opens: openTab('Settings'),
  },
  { where: 'the zones', address: './#/devices/gate', opens: openTab('Zones') },
  { where: 'the zones of a PTZ camera', address: './#/devices/yard', opens: openTab('Zones') },
  {
    where: 'the module values of a camera',
    address: './?modules=faces,plates,smart_search#/devices/gate',
    opens: openTab('Settings'),
  },
  { where: 'the filters of a mode', address: './?modeFilters=1#/settings/modes' },
  { where: 'a vehicle', address: './?modules=plates#/plates/vehicles' },
  { where: 'a list of plates', address: './?modules=plates#/plates/lists' },
  {
    where: 'a person',
    address: './?modules=faces#/faces',
    opens: async (page) => {
      await page
        .getByRole('button', { name: /^Person A/ })
        .first()
        .click();
    },
  },
  {
    where: 'a person with a sample picked',
    address: './?modules=faces#/faces',
    opens: async (page) => {
      await page
        .getByRole('button', { name: /^Person A/ })
        .first()
        .click();
      await page.getByRole('button', { name: 'Select', exact: true }).click();
      await page
        .getByRole('checkbox', { name: /^Sample of Person A/ })
        .first()
        .check();
      await expect(page.getByRole('button', { name: /^Remove 1/ })).toBeEnabled();
    },
  },
  {
    where: 'the plate formats of one’s own',
    address: './?modules=plates&ownFormats=1#/settings/intelligence',
    opens: openTab(/plates/i),
  },
  { where: 'Settings, Cameras', address: './#/settings/cameras' },
  {
    where: 'the tab of a module',
    address: './?modules=faces,plates,smart_search#/settings/intelligence',
    opens: openTab(/plates/i),
  },
  { where: 'Settings, API', address: './?tokens=demo#/settings/api' },
  {
    where: 'a token',
    address: './?tokens=demo#/settings/api',
    opens: async (page) => {
      await page.getByRole('button', { name: /^Gate opener/ }).click();
    },
  },
  { where: 'a case', address: './#/cases/shed-break-in' },
  {
    where: 'a user',
    address: './?varied=1#/settings/users',
    opens: async (page) => {
      await page.getByRole('button', { name: /^Ben/ }).click();
    },
  },
];

for (const place of LINK_PLACES) {
  test(`a row of links is a line of text high, and no link’s target lies over another control: ${place.where}`, async ({
    page,
  }) => {
    await page.goto(place.address);
    await place.opens?.(page);
    await expect(page.locator(LINK_ROW).first()).toBeVisible();
    const rows = await linkRows(page);
    await expect(rows.first()).toBeVisible();
    await fontsReady(page);
    const high = LINE + 1;
    // Soft where a row may be wrong in two ways at once: the run then names every link at fault.
    for (const row of await rows.all()) {
      if (!(await row.isVisible())) continue;
      const links = await row.locator('a, button').all();
      const tops = new Set<number>();
      for (const link of links) {
        const name = ((await link.textContent()) ?? '').trim();
        const box = await boxOf(link);
        tops.add(Math.round(box.y - (await boxOf(row)).y));
        expect(box.height, `${name}: drawn higher than its words`).toBeLessThanOrEqual(high);
        expect.soft(await controlsUnder(link), `what the target of ${name} lies over`).toEqual([]);
        const reach = await hitArea(link);
        expect(reach.height, `${name}: too short`).toBeGreaterThanOrEqual(TARGET);
        // A short word's target takes half the gap to its neighbours, 8 px at the least, up to 44.
        expect
          .soft(reach.width, `${name}: too narrow`)
          .toBeGreaterThanOrEqual(Math.min(TARGET, box.width + 16) - 1);
      }
      if (tops.size === 1) {
        // Without the padding and the line over it that a panel gives the row.
        const height = await row.evaluate((element) => {
          const style = getComputedStyle(element);
          return (
            element.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom)
          );
        });
        expect(height, 'a row of one line').toBeLessThanOrEqual(high);
      }
    }
  });
}
