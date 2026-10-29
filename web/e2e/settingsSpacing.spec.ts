import type { Page } from '@playwright/test';
import { expect, test } from './fixtures';

/*
 * The rhythm of the settings pages (Task 75): the cards and notes of a page sit in one stack, one
 * token (16 px) apart everywhere, and no loose paragraph or text sits between cards.
 */

const PLACES = [
  'general',
  'recording',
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

/*
 * Grouping and spacing: the Events card opens with its "Longest event" row (7eda00c4), and the
 * sub-heading "Event types" after it names a section: --space-6 (24 px, SettingRow.module.css)
 * under the row's box (rows of the 48 px rhythm touch), so it reads as a new section and not as
 * one more row; at a desk and on a phone alike.
 */
for (const [name, size] of [
  ['at a desk', { width: 1280, height: 800 }],
  ['on a phone', { width: 375, height: 812 }],
] as const) {
  test(`the Event types sub-heading opens a section under the Longest event row ${name}`, async ({
    page,
  }) => {
    await page.setViewportSize(size);
    await page.goto('./#/settings/recording');
    const card = page.getByRole('region', { name: 'Events' });
    const heading = card.getByRole('heading', { name: 'Event types', exact: true });
    await expect(heading).toBeVisible();
    const above = await heading.evaluate((element) => {
      // The heading sits in its sub-heading box, beside its (i).
      const row = (element.closest('[data-subheading]') ?? element).previousElementSibling;
      const box = row?.getBoundingClientRect();
      return { text: row?.textContent ?? '', bottom: box?.bottom ?? 0 };
    });
    expect(above.text).toContain('Longest event');
    const below = await heading.boundingBox();
    expect(Math.round((below?.y ?? 0) - above.bottom)).toBe(24);
  });
}
