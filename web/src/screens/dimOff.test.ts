import { readFileSync } from 'node:fs';
import { expect, test } from 'vitest';

/*
 * jsdom does not apply the stylesheet, so this reads it: every layer that is dimmed while a tile
 * is not live must also be named by the rule that lifts the dim when the setting is off.
 */
const css = readFileSync('src/screens/screens.module.css', 'utf8');
const rules = [...css.matchAll(/([^{}]+)\{([^{}]*)\}/g)].map((match) => ({
  selector: (match[1] ?? '').replace(/\/\*[\s\S]*?\*\//g, '').trim(),
  body: match[2] ?? '',
}));

const lastClass = (selector: string) => /(\.\w+)\s*$/.exec(selector.trim())?.[1];

test('every layer dimmed while a tile is not live is bright when the dim is off', () => {
  const dimmed = rules
    .filter((rule) => /brightness\(0\.\d+\)/.test(rule.body))
    .flatMap((rule) => rule.selector.split(','))
    .filter((selector) => selector.includes("data-state='playing'"))
    .map(lastClass);
  expect(dimmed.length).toBeGreaterThanOrEqual(2);

  const lifted = rules
    .filter((rule) => rule.body.includes('filter: none'))
    .flatMap((rule) => rule.selector.split(','))
    .filter((selector) => selector.includes("data-dim='off'"))
    .map(lastClass);
  for (const layer of dimmed) expect(lifted).toContain(layer);
});
