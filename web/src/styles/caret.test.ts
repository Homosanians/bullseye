import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, test } from 'vitest';

/*
 * A text caret is drawn only where the user can type. With the browser's caret
 * browsing on, or after a click on a heading the app focuses, it would blink in plain text.
 */

const base = readFileSync(resolve(import.meta.dirname, 'base.css'), 'utf8').replaceAll(
  '\r\n',
  '\n',
);

test('the page draws no caret, and every place one can type draws its own', () => {
  expect(base).toMatch(/body\s*\{[^}]*caret-color:\s*transparent;/);
  const typed =
    /input,\s*\ntextarea,\s*\n\[contenteditable\]:not\(\[contenteditable='false'\]\)\s*\{\s*caret-color:\s*auto;\s*\}/;
  expect(base).toMatch(typed);
});
