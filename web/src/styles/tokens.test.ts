import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { expect, test } from 'vitest';

// A checkout may convert line endings; the content must still be the same.
function read(path: string): string {
  return readFileSync(resolve(import.meta.dirname, path), 'utf8').replaceAll('\r\n', '\n');
}

test('src/styles/tokens.css is an unchanged copy of docs/design-system/tokens.css', () => {
  const source = read('../../../docs/design-system/tokens.css');
  const copy = read('./tokens.css');

  expect(source).toContain('--size-control: 32px');
  expect(copy, 'tokens drifted: run `npm run tokens:sync`').toBe(source);
});
