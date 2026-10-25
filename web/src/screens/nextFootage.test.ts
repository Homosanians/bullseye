import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import type { Coverage, TimeRange } from '../api/types';
import { WINDOW_MS } from '../video/recordedPlayer';
import { nextFootageOf, nextInLoaded, type LoadedCoverage } from './nextFootage';

/*
 * The player's next footage: from the coverage the timeline holds when it
 * can tell, and one footage/next request when it cannot. The player asks only after its own
 * listing of the ten minutes from the moment (WINDOW_MS) found nothing, so the gaps here are
 * longer than that, as the real player would ask about.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const iso = (ms: number) => new Date(ms).toISOString();

/** Footage from five hours to three hours ago, then from two hours ago to now: a gap of an hour. */
const FIRST_END = NOW - 3 * HOUR;
const RESUMES = NOW - 2 * HOUR;
const FOOTAGE: [number, number][] = [
  [NOW - 5 * HOUR, FIRST_END],
  [RESUMES, NOW],
];

/** The coverage of `footage` over [fromMs, toMs), as the box answers it, held for gate. */
function held(fromMs: number, toMs: number, footage = FOOTAGE): LoadedCoverage {
  const ranges = footage
    .filter(([start, end]) => end > fromMs && start < toMs)
    .map(([start, end]) => ({
      start: iso(Math.max(start, fromMs)),
      end: iso(Math.min(end, toMs)),
    }));
  const value: Coverage = {
    streams: [
      { role: 'main', ranges },
      { role: 'sub', ranges },
    ],
    drops: [],
  };
  return { deviceId: 'gate', fromMs, toMs, value };
}

/** A box whose footage/next answers `ranges`, counting what it is asked. */
function box(ranges: TimeRange[]) {
  const asked: string[] = [];
  const api = createApiClient({
    fetch: (input) => {
      asked.push(/footage\/[a-z]+/.exec(input)?.[0] ?? input);
      return Promise.resolve(
        new Response(JSON.stringify({ items: ranges }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      );
    },
  });
  return { api, asked };
}

test('a jump over a gap inside the coverage held asks the server nothing', async () => {
  const { api, asked } = box([]);
  const loaded = held(NOW - 6 * HOUR, NOW);
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  // From the end of the first run, over the hour, to where the footage goes on.
  expect(await next(FIRST_END)).toBe(RESUMES);
  expect(await next(RESUMES - WINDOW_MS)).toBe(RESUMES);
  expect(asked).toEqual([]);
});

test('a jump past the coverage held is exactly one footage/next request', async () => {
  const { api, asked } = box([{ start: iso(RESUMES), end: iso(NOW) }]);
  // The view holds only the first run: the gap after it runs past the end of what is held.
  const loaded = held(NOW - 7 * HOUR, FIRST_END + 30 * MINUTE);
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  expect(await next(FIRST_END)).toBe(RESUMES);
  expect(asked).toEqual(['footage/next']);
});

test('held footage inside the listing window, or over the moment, is out of date: the server is asked', async () => {
  const { api, asked } = box([{ start: iso(RESUMES), end: iso(NOW) }]);
  // Held as it was drawn: footage the player's listing just did not find, so retention removed it.
  const loaded = held(NOW - 6 * HOUR, NOW, [
    [NOW - 5 * HOUR, FIRST_END],
    [FIRST_END + 5 * MINUTE, FIRST_END + 20 * MINUTE],
    [RESUMES, NOW],
  ]);
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  expect(nextInLoaded(loaded, 'gate', 'sub', FIRST_END)).toBeUndefined();
  expect(await next(FIRST_END)).toBe(RESUMES);
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - 4 * HOUR)).toBeUndefined();
  expect(asked).toEqual(['footage/next']);
});

test('a stale held span past the window is answered from the coverage, and the player asking again from it reaches the server', async () => {
  // The box no longer has the run that started two hours ago; footage goes on an hour ago.
  const later = NOW - HOUR;
  const { api, asked } = box([{ start: iso(later), end: iso(NOW) }]);
  const loaded = held(NOW - 6 * HOUR, NOW);
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  const stale = await next(FIRST_END);
  expect(stale).toBe(RESUMES);
  expect(asked).toEqual([]);
  // The player lists from there, finds nothing, and asks once more from that moment.
  expect(await next(stale ?? 0)).toBe(later);
  expect(asked).toEqual(['footage/next']);
});

test('none after the moment is null, and another camera is always asked of the server', async () => {
  const { api, asked } = box([]);
  const next = nextFootageOf(api, 'gate', 'main', () => held(NOW - HOUR, NOW));
  expect(await next(NOW + HOUR)).toBeNull();
  const yard = nextFootageOf(api, 'yard', 'main', () => held(NOW - 6 * HOUR, NOW));
  expect(await yard(FIRST_END)).toBeNull();
  expect(asked).toEqual(['footage/next', 'footage/next']);
});

test('what the coverage held says, and when it cannot tell', () => {
  const loaded = held(NOW - 6 * HOUR, NOW - HOUR);
  expect(nextInLoaded(loaded, 'gate', 'sub', FIRST_END)).toBe(RESUMES);
  expect(nextInLoaded(loaded, 'yard', 'sub', FIRST_END)).toBeUndefined();
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - 7 * HOUR)).toBeUndefined();
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - HOUR)).toBeUndefined();
  expect(nextInLoaded(null, 'gate', 'sub', FIRST_END)).toBeUndefined();
  // Inside the window of the moment: the player's listing would have found it.
  expect(nextInLoaded(loaded, 'gate', 'sub', RESUMES - WINDOW_MS + 1)).toBeUndefined();
  // Footage held up to its end and none after the moment: the gap may run past it.
  expect(
    nextInLoaded(held(NOW - 6 * HOUR, FIRST_END + 30 * MINUTE), 'gate', 'sub', FIRST_END),
  ).toBeUndefined();
});
