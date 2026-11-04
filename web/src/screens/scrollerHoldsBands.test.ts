import { readFileSync } from 'node:fs';
import { expect, test } from 'vitest';

/*
 * jsdom does not lay out, so this reads the style sheets: an offline band's gray spans the
 * scroller's track row (`offlineBandLayer`, inset 0), so the row must never lie past the
 * scroller's box (a gray box over the scale and the other cameras).
 */
const css = readFileSync('src/screens/screens.module.css', 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
const bands = readFileSync('src/screens/timeline/offlineBands.module.css', 'utf8');
const rules = [...css.matchAll(/([^{}]+)\{([^{}]*)\}/g)].map((match) => ({
  selector: (match[1] ?? '').trim(),
  body: match[2] ?? '',
}));

test("the bands' gray is drawn only inside the scroller's track row", () => {
  expect(bands).toMatch(/\.offlineBandLayer\s*\{[^}]*inset:\s*0;[^}]*overflow:\s*hidden;/);
});

test('the scroller, which always stands, clips what it draws along its length', () => {
  const clips = rules.filter(
    (rule) => rule.selector === '.scroller' && /overflow-y:\s*clip;/.test(rule.body),
  );
  expect(clips).toHaveLength(1);
  // No scroller lies on its side any more.
  expect(css).not.toMatch(/data-horizontal/);
});
