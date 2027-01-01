import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * A filter that is saved on another page while it is being changed here. Nothing is written over unseen,
 * and the line that says so stands in the editor's foot, in sight beside Save on every width.
 */

interface Filter {
  id: string;
  name: string;
  conditions: { version: 1; all: unknown[] };
}
/** A request of another page: this one is not told. */
const elsewhere = (page: Page, method: string, path: string, body?: unknown) =>
  page.evaluate(
    async (of) =>
      (
        window as unknown as {
          __askElsewhere: (...of: [string, string, unknown]) => Promise<Filter>;
        }
      ).__askElsewhere(...of),
    [method, path, body] as [string, string, unknown],
  );

const editor = (page: Page) => page.getByRole('region', { name: /: conditions$/ });
const animal = (page: Page) => editor(page).getByRole('button', { name: 'Animal', exact: true });

for (const width of [375, 768, 1440]) {
  test(`at ${String(width)} px Save says that the filter was changed elsewhere before it writes over it`, async ({
    page,
  }) => {
    await page.setViewportSize({ width, height: 812 });
    await page.goto('./#/cases');
    await expect(page.getByRole('navigation', { name: 'Main' })).toBeVisible();
    const was = await elsewhere(page, 'POST', 'filters', {
      name: 'Gate at night',
      visibility: 'public',
      conditions: { version: 1, all: [{ kind: 'label', include: ['person'], leaveOut: [] }] },
    });
    const route = `filters/${was.id}`;
    await page.evaluate((id) => {
      window.location.hash = `#/events?filter=${id}&edit=1`;
    }, was.id);
    await expect(animal(page)).toHaveAttribute('aria-pressed', 'false');
    await animal(page).click();
    const theirs = {
      version: 1 as const,
      all: [{ kind: 'label', include: ['vehicle'], leaveOut: [] }],
    };
    await elsewhere(page, 'PUT', route, { name: was.name, conditions: theirs });

    const save = editor(page).getByRole('button', { name: 'Save', exact: true });
    await save.click();
    const line = editor(page).getByText(/^This filter was changed elsewhere/);
    await expect(line).toBeInViewport({ ratio: 1 });
    await expect(save).toBeInViewport({ ratio: 1 });
    await expect(save).toBeEnabled();
    expect((await elsewhere(page, 'GET', route)).conditions).toEqual(theirs);
    await expect(animal(page)).toHaveAttribute('aria-pressed', 'true');
    expect(
      await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth),
    ).toBeLessThanOrEqual(0);

    await editor(page).getByRole('button', { name: 'Take the new version' }).click();
    await expect(line).toHaveCount(0);
    await expect(animal(page)).toHaveAttribute('aria-pressed', 'false');
    await expect(save).toBeDisabled();

    // Mine, in place of theirs: the first Save after the line was read writes.
    await animal(page).click();
    await elsewhere(page, 'PUT', route, {
      name: was.name,
      conditions: was.conditions,
    });
    await save.click();
    await expect(line).toBeVisible();
    await save.click();
    await expect(save).toBeDisabled();
    await expect(line).toHaveCount(0);
    expect(JSON.stringify((await elsewhere(page, 'GET', route)).conditions)).toContain('animal');
  });
}
