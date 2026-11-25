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
const NAMES = 'getFeed|listEvents|listEventsPage|searchEvents|eventsSocketUrl';
/** A read or the socket by name, by a quoted key (`api['getFeed']`, `const k = 'getFeed'`), or by its path. */
const QUOTE = '[\'"\x60]';
const READS = new RegExp(`\\.(${NAMES})\\b|${QUOTE}(${NAMES})${QUOTE}|events/stream`);
/** The API client defines them; the shared hook's module is the one place that calls them. */
const ALLOWED = [
  `api${sep}`,
  `events${sep}liveEvents.ts`,
  `test${sep}`,
  // The test and mock sockets route the events address to their own fake.
  `video${sep}fakes.ts`,
  `video${sep}mockLive.ts`,
  // eventReads.lint.test.ts's probes: screens that break the rule on purpose, there only while that
  // test runs (alongside this one in a full run), and each one a lint error it checks.
  `screens${sep}__eventGuardProbes__${sep}`,
];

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
