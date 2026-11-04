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

test('a standing scroller clips what it draws along its length', () => {
  const standing = rules.find((rule) => rule.selector === '.scroller:not([data-horizontal])');
  expect(standing?.body).toMatch(/overflow-y:\s*clip;/);
});

test('a scroller on its side makes room for its open pictures', () => {
  const open = rules.find((rule) =>
    rule.selector.includes('.liveStagedPage:has(.scroller[data-horizontal][data-strip])'),
  );
  expect(open?.body).toMatch(/--scroller-height:\s*calc\(\s*var\(--size-scroller-bar\)\s*\+/);
});
