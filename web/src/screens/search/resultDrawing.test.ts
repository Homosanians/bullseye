import { readFileSync } from 'node:fs';
import { expect, test } from 'vitest';

/*
 * jsdom does not paint, so this reads the style sheet. A result off the screen is skipped
 * (`content-visibility: auto`) only where a mouse scrolls the list: on a phone the browser kept
 * skipping results that had scrolled onto the screen, and a row showed only its background
 *.
 */
const css = readFileSync('src/screens/search/search.module.css', 'utf8').replace(
  /\/\*[\s\S]*?\*\//g,
  '',
);

/** The style sheet with every `@media (hover: hover) and (pointer: fine) { … }` block cut out. */
function outsideFinePointer(sheet: string): string {
  let out = sheet;
  for (;;) {
    const at = out.search(/@media\s*\(hover:\s*hover\)\s*and\s*\(pointer:\s*fine\)\s*\{/);
    if (at < 0) return out;
    let depth = 0;
    let end = out.indexOf('{', at);
    for (; end < out.length; end += 1) {
      if (out[end] === '{') depth += 1;
      else if (out[end] === '}') {
        depth -= 1;
        if (depth === 0) break;
      }
    }
    out = out.slice(0, at) + out.slice(end + 1);
  }
}

test('a result off the screen is skipped only where a mouse scrolls the list, never on a touch screen', () => {
  expect(outsideFinePointer(css)).not.toMatch(/content-visibility:\s*auto/);
  // Where there is a mouse, a result far off the screen is still drawn only as it nears it.
  expect(css).toMatch(
    /@media\s*\(hover:\s*hover\)\s*and\s*\(pointer:\s*fine\)\s*\{[^@]*\.row,\s*\.card\s*\{\s*content-visibility:\s*auto;/,
  );
});
