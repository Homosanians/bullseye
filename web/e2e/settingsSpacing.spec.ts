import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The rhythm of the settings pages (Task 75): the cards and notes of a page sit in one stack, one
 * token (16 px) apart everywhere, and no loose paragraph or text sits between cards.
 */

const PLACES = [
  'general',
  'recording',
  'events',
  'storage/storage',
  'storage/retention',
  'cameras',
  'cameras/gate',
  'notifications',
  'users',
  'network',
  'system',
];

interface Finding {
  where: string;
  problem: string;
}

/** Every container of cards: its visible children must be a stack with one gap, and no bare text. */
async function audit(page: Page): Promise<Finding[]> {
  return page.evaluate(() => {
    const found: { where: string; problem: string }[] = [];
    const root = document.querySelector('main') ?? document.body;
    const containers = new Set<Element>();
    for (const card of root.querySelectorAll('section')) {
      const parent = card.parentElement;
      if (parent && !parent.closest('section')) containers.add(parent);
    }
    // The stack a form sits in holds the notes and tables around it.
    for (const form of [...containers].filter((c) => c.tagName === 'FORM')) {
      if (form.parentElement) containers.add(form.parentElement);
    }
    for (const container of containers) {
      const where = `${container.tagName.toLowerCase()}.${container.className}`;
      for (const node of container.childNodes) {
        if (node.nodeType === Node.TEXT_NODE && (node.textContent ?? '').trim() !== '') {
          found.push({ where, problem: `bare text "${node.textContent?.trim().slice(0, 30)}"` });
        }
      }
      let previous: Element | null = null;
      for (const child of container.children) {
        if ((child as HTMLElement).offsetHeight === 0) continue;
        // Out of the flow (an empty live region, base.css): it takes no room and no gap.
        if (['absolute', 'fixed'].includes(getComputedStyle(child).position)) continue;
        if (child.tagName === 'P' && !child.hasAttribute('data-setting-note')) {
          found.push({ where, problem: `bare <p> "${child.textContent.slice(0, 30)}"` });
        }
        if (previous) {
          const gap = Math.round(
            child.getBoundingClientRect().top - previous.getBoundingClientRect().bottom,
          );
          if (gap !== 16) {
            found.push({
              where,
              problem: `gap ${gap} px before "${child.textContent.slice(0, 30)}"`,
            });
          }
        }
        previous = child;
      }
    }
    return found;
  });
}

for (const place of PLACES) {
  test(`on settings/${place} the cards and notes are one gap apart, with no bare text`, async ({
    page,
  }) => {
    await page.goto(`./#/settings/${place}`);
    await expect(page.getByRole('heading', { level: 2 }).first()).toBeVisible();
    if (place === 'cameras/gate') {
      await page.getByRole('tab', { name: 'Settings' }).click();
      await expect(page.getByRole('form', { name: 'Gate settings' })).toBeVisible();
    }
    // Everything on the page has rendered when its form (or the page's last card) is there.
    await page.waitForTimeout(300);
    expect(await audit(page)).toEqual([]);
  });
}
