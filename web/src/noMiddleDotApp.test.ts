import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { expect, test } from 'vitest';

/*
 * Never "·" as a separator in UI text ("let's never use them"). The whole app says
 * nothing with a middle dot: a comma, a muted second span, or a label and its value instead.
 * Comments may still use one (a product in a formula, an old string named as a Don't).
 *
 * The filters, the Events screen and the files the Events work changes have their own scan
 * (filters/noMiddleDot.test.ts); they are left out here until that work lands.
 */

const ROOT = __dirname;

const ELSEWHERE = [
  'filters/',
  'screens/events/',
  'screens/search/QuickPlayer.tsx',
  'screens/search/ResultRow.tsx',
  'screens/search/EventResults.tsx',
  'App.tsx',
  'designSystem/DesignSystemPage.tsx',
  'feed/FeedList.tsx',
  'screens/TimeScroller.tsx',
  'screens/alerts/RulesList.tsx',
  'screens/settings/NotificationsSection.tsx',
];

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);
    return statSync(full).isDirectory() ? sources(full) : [full];
  });
}

function scanned(file: string): boolean {
  const path = relative(ROOT, file).split(sep).join('/');
  if (!/\.(ts|tsx)$/.test(path)) return false;
  if (/\.test\.tsx?$/.test(path) || path.endsWith('.d.ts')) return false;
  if (path.startsWith('test/') || path.includes('/generated/')) return false;
  return !ELSEWHERE.some((other) =>
    other.endsWith('/') ? path.startsWith(other) : path === other,
  );
}

function code(text: string): string {
  // Comments out: block comments, then line comments that start a line or follow code.
  return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');
}

test('no screen draws a middle-dot separator', () => {
  const found = sources(ROOT)
    .filter(scanned)
    .flatMap((file) =>
      code(readFileSync(file, 'utf8'))
        .split('\n')
        .filter((line) => /·|\\u00b7|&middot;/i.test(line))
        .map((line) => `${relative(ROOT, file)}: ${line.trim()}`),
    );
  expect(found).toEqual([]);
});
