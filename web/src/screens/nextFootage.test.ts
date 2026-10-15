import { expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { createMockControlPlane } from '../api/mock';
import type { Coverage } from '../api/types';
import { nextFootageOf, nextInLoaded, type LoadedCoverage } from './nextFootage';

/*
 * The player's next footage: from the coverage the timeline holds when it
 * can tell, and one footage/next request when the gap runs past it.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const iso = (ms: number) => new Date(ms).toISOString();

/** The mocked box, counting what it is asked by route. */
function counted() {
  const box = createMockControlPlane(NOW);
  const asked: string[] = [];
  const fetch: typeof box.fetch = (input, init) => {
    asked.push(/api\/v1\/devices\/[^/]+\/([^?]*)/.exec(input)?.[1] ?? input);
    return box.fetch(input, init);
  };
  return { api: createApiClient({ fetch }), asked };
}

/** The mock's coverage of gate: six hours to two hours ago, then from 10:09:40 to now. */
const held = (fromMs: number, toMs: number): LoadedCoverage => {
  const ranges = [
    { start: iso(NOW - 6 * HOUR), end: iso(NOW - 2 * HOUR) },
    { start: iso(NOW - 110 * MINUTE - 20_000), end: iso(NOW) },
  ]
    .filter((range) => Date.parse(range.end) > fromMs && Date.parse(range.start) < toMs)
    .map((range) => ({
      start: iso(Math.max(Date.parse(range.start), fromMs)),
      end: iso(Math.min(Date.parse(range.end), toMs)),
    }));
  const value: Coverage = {
    streams: [
      { role: 'main', ranges },
      { role: 'sub', ranges },
    ],
    drops: [],
  };
  return { deviceId: 'gate', fromMs, toMs, value };
};

test('a jump inside the coverage held asks the box nothing', async () => {
  const { api, asked } = counted();
  const loaded = held(NOW - 6 * HOUR, NOW);
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  // From the end of the first run, over the gap, to where the footage goes on.
  expect(await next(NOW - 2 * HOUR)).toBe(NOW - 110 * MINUTE - 20_000);
  expect(await next(NOW - 2 * HOUR + 5 * MINUTE)).toBe(NOW - 110 * MINUTE - 20_000);
  expect(asked).toEqual([]);
});

test('footage held over the moment is out of date, as the player found none there: the box is asked', async () => {
  const asked: string[] = [];
  // Held as it was drawn: footage six hours back, which retention has removed since.
  const loaded = held(NOW - 6 * HOUR, NOW);
  const resumes = { start: iso(NOW - 110 * MINUTE - 20_000), end: iso(NOW) };
  const api = createApiClient({
    fetch: (input) => {
      asked.push(/footage\/[a-z]+/.exec(input)?.[0] ?? input);
      return Promise.resolve(
        new Response(JSON.stringify({ items: [resumes] }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      );
    },
  });
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - 3 * HOUR)).toBeUndefined();
  expect(await next(NOW - 3 * HOUR)).toBe(NOW - 110 * MINUTE - 20_000);
  expect(asked).toEqual(['footage/next']);
});

test('a jump past the coverage held is exactly one footage/next request', async () => {
  const { api, asked } = counted();
  // The view holds only the first run: the gap after it runs past the end of what is held.
  const loaded = held(NOW - 7 * HOUR, NOW - 2 * HOUR + 5 * MINUTE);
  const next = nextFootageOf(api, 'gate', 'sub', () => loaded);

  expect(await next(NOW - 2 * HOUR)).toBe(NOW - 110 * MINUTE - 20_000);
  expect(asked).toEqual(['footage/next']);
});

test('a moment outside the coverage held, or of another camera, is asked of the box once; none after is null', async () => {
  const { api, asked } = counted();
  const holding = vi.fn(() => held(NOW - HOUR, NOW));
  const next = nextFootageOf(api, 'gate', 'main', holding);
  expect(await next(NOW - 3 * HOUR)).toBe(NOW - 3 * HOUR);
  expect(await next(NOW + HOUR)).toBeNull();
  expect(asked).toEqual(['footage/next', 'footage/next']);

  const yard = nextFootageOf(api, 'yard', 'main', () => held(NOW - 6 * HOUR, NOW));
  await yard(NOW - 2 * HOUR);
  expect(asked).toHaveLength(3);
});

test('what the coverage held says, and when it cannot tell', () => {
  const loaded = held(NOW - 6 * HOUR, NOW - HOUR);
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - 2 * HOUR)).toBe(NOW - 110 * MINUTE - 20_000);
  // A span that ends within the second after the moment does not count.
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - 2 * HOUR - 500)).toBe(
    NOW - 110 * MINUTE - 20_000,
  );
  expect(nextInLoaded(loaded, 'yard', 'sub', NOW - 2 * HOUR)).toBeUndefined();
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - 7 * HOUR)).toBeUndefined();
  expect(nextInLoaded(loaded, 'gate', 'sub', NOW - HOUR)).toBeUndefined();
  expect(nextInLoaded(null, 'gate', 'sub', NOW - 2 * HOUR)).toBeUndefined();
  // Footage held up to its end and none after the moment: the gap may run past it.
  expect(
    nextInLoaded(held(NOW - 6 * HOUR, NOW - 2 * HOUR + 5 * MINUTE), 'gate', 'sub', NOW - 2 * HOUR),
  ).toBeUndefined();
});
