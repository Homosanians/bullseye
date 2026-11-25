import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { expect, test } from 'vitest';

/**
 * Event views read events only through the shared live hook (`events/liveEvents.ts`), which also
 * hears the events socket and reads again after it comes back. A view that
 * asks the API client for events itself misses what arrives while it is open. ESLint's
 * `no-restricted-properties` says the same at lint time; this keeps it true in the test run.
 */

const SRC = join(__dirname, '..');
const READS = /\.(getFeed|listEvents|listEventsPage|searchEvents)\s*\(/;
/** The API client defines them; the shared hook's module is the one place that calls them. */
const ALLOWED = [`api${sep}`, `events${sep}liveEvents.ts`, `test${sep}`];

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return sources(path);
    return /\.tsx?$/.test(name) && !/\.test\.tsx?$/.test(name) ? [path] : [];
  });
}

test('no screen reads events from the API client past the shared live hook', () => {
  const offenders = sources(SRC)
    .map((path) => relative(SRC, path))
    .filter((path) => !ALLOWED.some((allowed) => path.startsWith(allowed)))
    .filter((path) => READS.test(readFileSync(join(SRC, path), 'utf8')));
  expect(offenders).toEqual([]);
});
