import { readFileSync, readdirSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';
import { expect, test } from 'vitest';

/*
 * Guards against the browser's own look leaking in: a link in its default blue, visited purple and
 * underline, or a rule that names a token nobody declared (it then falls back to nothing, silently).
 */

const SRC = resolve(import.meta.dirname, '..');

function cssFiles(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return cssFiles(path);
    return entry.name.endsWith('.css') ? [path] : [];
  });
}

const read = (path: string) => readFileSync(path, 'utf8').replaceAll('\r\n', '\n');
const files = cssFiles(SRC).map((path) => ({
  name: relative(SRC, path).replaceAll('\\', '/'),
  css: read(path),
}));

test('every link takes the link token and no underline unless a component says otherwise', () => {
  const base = files.find((file) => file.name === 'styles/base.css')?.css ?? '';
  const rule = /:where\(a\)\s*\{([^}]*)\}/.exec(base)?.[1] ?? '';

  expect(rule).toContain('color: var(--color-text-accent)');
  expect(rule).toContain('text-decoration: none');
});

test('no style sheet gives a visited link a look of its own', () => {
  const visited = files.filter((file) => file.css.includes(':visited')).map((file) => file.name);

  expect(visited).toEqual([]);
});

function sourceFiles(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return sourceFiles(path);
    return /\.tsx?$/.test(entry.name) && !entry.name.includes('.test.') ? [path] : [];
  });
}

test('every custom property a style sheet reads is declared somewhere', () => {
  const declared = new Set([
    ...files.flatMap((file) => [...file.css.matchAll(/(--[\w-]+)\s*:/g)].map((m) => m[1] ?? '')),
    // Set from a component's inline style (`style={{ '--share': … }}`).
    ...sourceFiles(SRC).flatMap((path) =>
      [...read(path).matchAll(/['"](--[\w-]+)['"]\s*[:\],]/g)].map((m) => m[1] ?? ''),
    ),
  ]);
  const missing = files.flatMap((file) =>
    // A read with a fallback (`var(--check-color, …)`) is allowed to be undeclared.
    [...file.css.matchAll(/var\((--[\w-]+)\s*\)/g)]
      .map((m) => m[1] ?? '')
      .filter((name) => !declared.has(name))
      .map((name) => `${file.name}: ${name}`),
  );

  expect(missing).toEqual([]);
});
