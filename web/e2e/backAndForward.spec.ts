import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The browser's Back and Forward over a page with something unsaved. The question never costs a step of
 * the history: staying leaves it as it was, and going on arrives where Back or Forward was going.
 */

const DAYS = 'Keep events for';

const rail = (page: Page, name: string) =>
  page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name, exact: true }).click();
const at = (page: Page, hash: string) => expect.poll(() => new URL(page.url()).hash).toBe(hash);
const steps = (page: Page) => page.evaluate(() => window.history.length);
const back = (page: Page, by = -1) =>
  page.evaluate((count) => {
    window.history.go(count);
  }, by);

const question = (page: Page) => page.getByRole('dialog', { name: 'Discard unsaved changes?' });
const answer = (page: Page, name: 'Cancel' | 'Discard changes') =>
  question(page).getByRole('button', { name }).click();

const days = (page: Page) => page.getByRole('spinbutton', { name: DAYS });
async function change(page: Page) {
  await days(page).fill('14');
  await expect(page.getByRole('button', { name: 'Save' })).toBeEnabled();
}
async function putBack(page: Page) {
  await expect(days(page)).toHaveValue('14');
  await days(page).fill('90');
  await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
}

/** Devices, Cases, then the System page of Settings, each a step. */
async function openThree(page: Page) {
  await page.goto('./#/devices');
  await rail(page, 'Cases');
  await at(page, '#/cases');
  await rail(page, 'Settings');
  await page
    .getByRole('navigation', { name: 'Settings' })
    .getByRole('link', { name: 'System', exact: true })
    .click();
  await at(page, '#/settings/system');
}

/** From the System page back to Cases: over the first page of Settings. */
const TO_CASES = -2;

test('Back refused leaves the history as it was', async ({ page }) => {
  await openThree(page);
  const before = await steps(page);
  await change(page);

  await back(page, TO_CASES);
  await expect(question(page)).toBeVisible();
  await at(page, '#/settings/system');
  await answer(page, 'Cancel');
  await putBack(page);

  expect(await steps(page)).toBe(before);
  await page.goBack();
  await at(page, '#/settings');
  await page.goBack();
  await at(page, '#/cases');
  await page.goBack();
  await at(page, '#/devices');
  for (const hash of ['#/cases', '#/settings', '#/settings/system']) {
    await page.goForward();
    await at(page, hash);
  }
});

test('Back, and the changes discarded, arrives where Back was going, with the way forward kept', async ({
  page,
}) => {
  await openThree(page);
  const before = await steps(page);
  await change(page);

  await back(page, TO_CASES);
  await answer(page, 'Discard changes');
  await at(page, '#/cases');
  expect(await steps(page)).toBe(before);

  await back(page, 2);
  await at(page, '#/settings/system');
  await expect(days(page)).toHaveValue('90');
  await back(page, TO_CASES);
  await at(page, '#/cases');
  await page.goBack();
  await at(page, '#/devices');
});

test('Forward refused, and then followed, goes forward', async ({ page }) => {
  await openThree(page);
  await rail(page, 'Devices');
  await at(page, '#/devices');
  await page.goBack();
  await change(page);

  await back(page, 1);
  await answer(page, 'Cancel');
  await at(page, '#/settings/system');
  await expect(days(page)).toHaveValue('14');
  await back(page, 1);
  await answer(page, 'Discard changes');
  await at(page, '#/devices');
  await page.goBack();
  await at(page, '#/settings/system');
});

test('a link refused leaves no step behind, and Forward still goes where it went', async ({
  page,
}) => {
  await openThree(page);
  await rail(page, 'Devices');
  await at(page, '#/devices');
  await page.goBack();
  const before = await steps(page);
  await change(page);

  await rail(page, 'Events');
  await answer(page, 'Cancel');
  await at(page, '#/settings/system');
  await putBack(page);
  expect(await steps(page)).toBe(before);
  await page.goForward();
  await at(page, '#/devices');
  await page.goBack();
  await page.goBack();
  await at(page, '#/settings');
});

test('a link followed after the question is one step', async ({ page }) => {
  await openThree(page);
  await change(page);
  await rail(page, 'Devices');
  await answer(page, 'Discard changes');
  await at(page, '#/devices');
  await page.goBack();
  await at(page, '#/settings/system');
});

test('after a reload the steps before it are still counted', async ({ page }) => {
  await openThree(page);
  await page.reload();
  await change(page);
  await back(page, TO_CASES);
  await answer(page, 'Discard changes');
  await at(page, '#/cases');
  await back(page, 2);
  await at(page, '#/settings/system');
});

test('a step of an older version, which counted none, is refused without leaving the app', async ({
  page,
}) => {
  await openThree(page);
  await back(page, TO_CASES);
  await at(page, '#/cases');
  await page.evaluate(() => {
    window.history.replaceState(null, '');
  });
  await page.reload();
  await page.evaluate(() => {
    window.history.replaceState(null, '');
  });
  await back(page, 2);
  await at(page, '#/settings/system');
  await change(page);

  await back(page, TO_CASES);
  await expect(question(page)).toBeVisible();
  await at(page, '#/settings/system');
  await answer(page, 'Cancel');
  await expect(days(page)).toHaveValue('14');
  // Discarded, it still arrives.
  await rail(page, 'Cases');
  await answer(page, 'Discard changes');
  await at(page, '#/cases');
});

test('the camera panel in Devices goes back one step, not two', async ({ page }) => {
  await page.goto('./#/cases');
  await rail(page, 'Devices');
  await page.getByRole('button', { name: 'Gate', exact: true }).first().click();
  await at(page, '#/devices/gate');
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  const volume = panel.getByRole('spinbutton', { name: 'Talk volume' });
  await volume.fill('40');
  const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });

  await back(page);
  await ask.getByRole('button', { name: 'Cancel' }).click();
  await at(page, '#/devices/gate');
  await expect(volume).toHaveValue('40');

  await back(page);
  await ask.getByRole('button', { name: 'Discard changes' }).click();
  await at(page, '#/devices');
  await page.goBack();
  await at(page, '#/cases');
});

test('Back pressed twice at once stays where it was refused', async ({ page }) => {
  await page.goto('./#/cases');
  await rail(page, 'Devices');
  await page.getByRole('button', { name: 'Gate', exact: true }).first().click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  const volume = panel.getByRole('spinbutton', { name: 'Talk volume' });
  await volume.fill('40');
  const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });

  for (let round = 0; round < 3; round += 1) {
    await page.evaluate(() => {
      window.history.back();
      window.history.back();
    });
    await expect(ask).toBeVisible();
    await at(page, '#/devices/gate');
    await ask.getByRole('button', { name: 'Cancel' }).click();
    // Nothing is still on its way: the address stays.
    await page.waitForTimeout(300);
    await at(page, '#/devices/gate');
    await expect(ask).toBeHidden();
    await expect(volume).toHaveValue('40');
  }
  await volume.fill('100');
  await page.goBack();
  await at(page, '#/devices');
  await page.goBack();
  await at(page, '#/cases');
});

/** Gate's panel, Devices, and Gate's panel again: two entries of one address around another. */
async function openGateTwice(page: Page) {
  await page.goto('./#/cases');
  await rail(page, 'Devices');
  const gate = page.getByRole('button', { name: 'Gate', exact: true }).first();
  await gate.click();
  await at(page, '#/devices/gate');
  await rail(page, 'Devices');
  await at(page, '#/devices');
  await gate.click();
  await at(page, '#/devices/gate');
}

async function changeVolume(page: Page) {
  const panel = page.getByRole('complementary', { name: 'Gate' });
  await panel.getByRole('tab', { name: 'Settings' }).click();
  const volume = panel.getByRole('spinbutton', { name: 'Talk volume' });
  await volume.fill('40');
  return volume;
}

const PRESSES = {
  'in one task': async (page: Page, by: number) => {
    await page.evaluate((count) => {
      window.history.go(count);
      window.history.go(count);
    }, by);
  },
  'one after the other': async (page: Page, by: number) => {
    await page.evaluate(
      (count) =>
        new Promise<void>((resolve) => {
          window.history.go(count);
          setTimeout(() => {
            window.history.go(count);
            resolve();
          }, 0);
        }),
      by,
    );
  },
};

for (const [how, press] of Object.entries(PRESSES)) {
  for (const way of ['Back', 'Forward'] as const) {
    test(`${way} pressed twice, ${how}, over an entry of the same address leaves the app usable`, async ({
      page,
    }) => {
      await openGateTwice(page);
      if (way === 'Forward') {
        await back(page, -2);
        // The same address: nothing tells of the arrival but the entry's own place.
        await expect
          .poll(() =>
            page.evaluate(
              () => (window.history.state as { bullseyePlace: { at: number } }).bullseyePlace.at,
            ),
          )
          .toBe(2);
      }
      const volume = await changeVolume(page);
      const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });

      await press(page, way === 'Back' ? -1 : 1);
      await expect(ask).toBeVisible();
      await at(page, '#/devices/gate');
      await ask.getByRole('button', { name: 'Cancel' }).click();
      await page.waitForTimeout(500);
      await expect(volume).toHaveValue('40');

      // Every way on still works: a link, and the question's answer.
      await rail(page, 'Cases');
      await ask.getByRole('button', { name: 'Discard changes' }).click();
      await at(page, '#/cases');
      await rail(page, 'Devices');
      await at(page, '#/devices');
    });

    test(`${way} pressed twice, ${how}, and the changes discarded, leaves the page`, async ({
      page,
    }) => {
      await openGateTwice(page);
      if (way === 'Forward') {
        await back(page, -2);
        await page.waitForTimeout(300);
      }
      await changeVolume(page);
      const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });
      await press(page, way === 'Back' ? -1 : 1);
      await ask.getByRole('button', { name: 'Discard changes' }).click();
      await at(page, '#/devices');
      await expect(page.getByRole('complementary', { name: 'Gate' })).toBeHidden();
    });
  }
}

test('a step back to the page shown that never arrives does not hold the next one', async ({
  page,
}) => {
  await openGateTwice(page);
  await changeVolume(page);
  const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });
  await page.evaluate(() => {
    const go = window.history.go.bind(window.history);
    go(-1);
    // What a browser may do to a page that makes many steps: it drops them.
    window.history.go = () => undefined;
  });
  await ask.getByRole('button', { name: 'Cancel' }).click();
  await rail(page, 'Cases');
  await ask.getByRole('button', { name: 'Discard changes' }).click();
  await at(page, '#/cases');
});

/** What the app's own service worker holds, as a press on a notification calls it. */
interface WorkerScope {
  openAt: (path: string) => Promise<void>;
  registration: { scope: string };
  clients: {
    matchAll: (of: { type: 'window' }) => Promise<{ navigate: (to: string) => Promise<unknown> }[]>;
  };
}

/** The app's service worker, in control of the page as where notifications are on. */
async function workerOf(page: Page) {
  await page.evaluate(async () => {
    const container = navigator.serviceWorker;
    await container.register('sw.js');
    if (container.controller === null)
      await new Promise((resolve) => {
        container.addEventListener('controllerchange', resolve, { once: true });
      });
  });
  const [worker] = page.context().serviceWorkers();
  if (worker === undefined) throw new Error('no service worker');
  return worker;
}

const NOTICES = {
  'a notice': async (page: Page, path: string) => {
    const worker = await workerOf(page);
    await worker.evaluate((to) => (self as unknown as WorkerScope).openAt(to), path);
  },
  // A worker of the version before steers the window itself.
  'a notice, by an older worker,': async (page: Page, path: string) => {
    const worker = await workerOf(page);
    await worker.evaluate(async (to) => {
      const scope = self as unknown as WorkerScope;
      const [shown] = await scope.clients.matchAll({ type: 'window' });
      await shown?.navigate(scope.registration.scope + to);
    }, path);
  },
};

for (const [what, press] of Object.entries(NOTICES)) {
  test(`${what} opened is a step like any other: Back refused from it loses none`, async ({
    page,
  }) => {
    await page.goto('./#/devices');
    await rail(page, 'Cases');
    await at(page, '#/cases');
    await press(page, '#/settings/system');
    await at(page, '#/settings/system');
    await change(page);

    await back(page);
    await answer(page, 'Cancel');
    await at(page, '#/settings/system');
    await putBack(page);
    await page.goBack();
    await at(page, '#/cases');
    await page.goBack();
    await at(page, '#/devices');
  });

  test(`${what} refused over unsaved changes leaves no step behind Back`, async ({ page }) => {
    await openThree(page);
    await change(page);

    await press(page, '#/devices/gate');
    await expect(question(page)).toBeVisible();
    await at(page, '#/settings/system');
    await answer(page, 'Cancel');
    await putBack(page);
    await page.goBack();
    await at(page, '#/settings');

    // Followed after all, it opens.
    await page.goForward();
    await at(page, '#/settings/system');
    await change(page);
    await press(page, '#/devices/gate');
    await answer(page, 'Discard changes');
    await at(page, '#/devices/gate');
    await page.goBack();
    await at(page, '#/settings/system');
  });
}

test('a notice opened in a browser that does not number its entries is a step like any other', async ({
  page,
}) => {
  await page.addInitScript(() => {
    Object.defineProperty(window, 'navigation', { value: undefined });
  });
  await page.goto('./#/devices');
  await rail(page, 'Cases');
  await at(page, '#/cases');
  await NOTICES['a notice'](page, '#/settings/system');
  await change(page);
  await back(page);
  await answer(page, 'Cancel');
  await putBack(page);
  await page.goBack();
  await at(page, '#/cases');
});

test('a notice refused adds nothing to the history', async ({ page }) => {
  await openThree(page);
  await change(page);
  const before = await steps(page);
  await NOTICES['a notice'](page, '#/devices/gate');
  await answer(page, 'Cancel');
  expect(await steps(page)).toBe(before);
});

test('a page of the version before, which does not answer the worker, is still taken to the notice', async ({
  page,
}) => {
  await page.addInitScript(() => {
    navigator.serviceWorker.addEventListener('message', (event) => {
      event.stopImmediatePropagation();
    });
  });
  await page.goto('./#/devices');
  await NOTICES['a notice'](page, '#/cases');
  await at(page, '#/cases');
});

test('the camera settings in Live, a tab chosen on the way, go back to the camera', async ({
  page,
}) => {
  await page.goto('./#/live');
  await page
    .getByRole('figure', { name: 'Gate' })
    .getByRole('button', { name: 'Show Gate large' })
    .click();
  await at(page, '#/live/gate');
  await page.getByRole('button', { name: 'Camera settings' }).click();
  const panel = page.getByRole('complementary', { name: 'Gate' });
  // A tab takes the address of the one before it: no step of its own.
  await panel.getByRole('tab', { name: 'Settings' }).click();
  await at(page, '#/live/gate?settings=settings');
  const volume = panel.getByRole('spinbutton', { name: 'Talk volume' });
  await volume.fill('40');
  const ask = page.getByRole('dialog', { name: 'Discard changes to Gate?' });

  await back(page);
  await ask.getByRole('button', { name: 'Cancel' }).click();
  await at(page, '#/live/gate?settings=settings');
  await expect(volume).toHaveValue('40');

  await back(page);
  await ask.getByRole('button', { name: 'Discard changes' }).click();
  await at(page, '#/live/gate');
  await page.goBack();
  await at(page, '#/live');
  await page.goForward();
  await at(page, '#/live/gate');
});

for (const way of ['Discard changes', 'Save and continue'] as const) {
  test(`a changed filter left by Back with ${way} arrives where Back was going`, async ({
    page,
  }) => {
    await page.goto('./#/cases');
    await rail(page, 'Devices');
    await rail(page, 'Events');
    await page.getByRole('button', { name: 'New filter' }).click();
    const editor = page.getByRole('region', { name: 'New filter: conditions' });
    const name = editor.getByRole('textbox', { name: 'Name' });
    await name.fill('Back gate');
    const ask = page.getByRole('dialog', { name: 'Leave the filter?' });

    await back(page);
    await ask.getByRole('button', { name: 'Keep editing' }).click();
    await expect.poll(() => page.url()).toContain('#/events');
    await expect(name).toHaveValue('Back gate');

    await back(page);
    await ask.getByRole('button', { name: way }).click();
    await at(page, '#/devices');
    await page.goBack();
    await at(page, '#/cases');
    await page.goForward();
    await page.goForward();
    await expect.poll(() => page.url()).toContain('#/events');
  });
}
