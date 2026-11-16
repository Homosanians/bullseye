import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from 'vitest';

/*
 * Never "·" as a separator in UI text ("let's never use them"). The filters and
 * the Events screen, and the search parts the Events page draws (its results, player and details),
 * say nothing with a middle dot: a comma, a muted second span, or a label and its value instead.
 * Comments may still name the old strings, as the design system's Don'ts do.
 */

const ROOT = join(__dirname, '..');
const SCANNED = [
  'filters',
  'screens/events',
  'screens/search/QuickPlayer.tsx',
  'screens/search/ResultRow.tsx',
  'screens/search/EventResults.tsx',
  'screens/search/ResultCard.tsx',
  'modules/smart_search',
];

function sources(path: string): string[] {
  const full = join(ROOT, path);
  if (statSync(full).isFile()) return [full];
  return readdirSync(full).flatMap((name) => sources(join(path, name)));
}

function code(text: string): string {
  // Comments out: block comments, then line comments that start a line or follow code.
  return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');
}

test('the filters and the Events screen draw no middle-dot separator', () => {
  const found = SCANNED.flatMap(sources)
    .filter((file) => /\.(ts|tsx)$/.test(file) && !/\.test\.tsx?$/.test(file))
    .flatMap((file) =>
      code(readFileSync(file, 'utf8'))
        .split('\n')
        .filter((line) => line.includes('·') || line.includes('\\u00b7'))
        .map((line) => `${file.slice(ROOT.length + 1)}: ${line.trim()}`),
    );
  expect(found).toEqual([]);
});
