import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  STILL_AT_HEADER,
  STILL_URLS_KEPT,
  StillLoader,
  type StillFetch,
  type StillResult,
} from '../search/stills';
import {
  KeyframeWalk,
  walkThrough,
  WALK_AHEAD,
  WALK_AHEAD_DECODED,
  WALK_PICTURE_MS,
  WALK_PICTURES_KEPT,
  WalkPictures,
  type KeyframeWalkOptions,
} from './keyframeWalk';
import type { Span } from './playbackSchedule';

/*
 * The keyframe walk of 32× and above: the clock moves at the speed over the footage, and one
 * keyframe is shown at each step of the display rate, never the same one twice and never one
 * from before the one on screen, over the gaps as playback skips them.
 */

const T0 = Date.parse('2026-10-13T08:00:00Z');
const SECOND = 1000;
const MINUTE = 60 * SECOND;
const HOUR = 60 * MINUTE;

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(T0 + 6 * HOUR);
});

afterEach(() => {
  vi.useRealTimers();
});

/** A box whose keyframes are every `everyMs`: the still of a moment is of the keyframe at or before it. */
function stillsEvery(
  everyMs: number,
  footage: readonly Span[] = [],
  delays?: (at: number) => number,
) {
  const asked: number[] = [];
  const load = (atMs: number, signal: AbortSignal): Promise<StillResult> => {
    asked.push(atMs);
    const inside = footage.length === 0 || footage.some((s) => s.startMs <= atMs && atMs < s.endMs);
    const keyframe = atMs - (atMs % everyMs);
    const result: StillResult = inside
      ? { kind: 'picture', url: `still:${String(keyframe)}`, keyframeAt: keyframe }
      : { kind: 'none', reason: 'no-recording' };
    return new Promise((resolve) => {
      const timer = setTimeout(
        () => {
          resolve(result);
        },
        delays?.(atMs) ?? 10,
      );
      signal.addEventListener('abort', () => {
        clearTimeout(timer);
        resolve({ kind: 'none', reason: 'aborted' });
      });
    });
  };
  return { asked, load };
}

function walkWith(
  options: Partial<KeyframeWalkOptions> & Pick<KeyframeWalkOptions, 'load'>,
  startMs: number,
  speed: number,
) {
  const shown: { url: string; atMs: number }[] = [];
  const times: number[] = [];
  const edges: number[] = [];
  const walk = new KeyframeWalk(
    {
      now: () => Date.now(),
      nowMs: () => Date.now(),
      footage: () => null,
      onTime: (ms) => times.push(ms),
      onPicture: (url, atMs) => shown.push({ url, atMs }),
      onEdge: (atMs) => edges.push(atMs),
      ...options,
    },
    startMs,
    speed,
  );
  return { walk, shown, times, edges };
}

test('the walk goes over the footage as playback does: through a gap at no cost, plain time where nothing is known', () => {
  const footage = [
    { startMs: T0, endMs: T0 + 10 * SECOND },
    { startMs: T0 + MINUTE, endMs: T0 + 2 * MINUTE },
  ];
  const loaded = { fromMs: T0 - HOUR, toMs: T0 + HOUR };
  expect(walkThrough(footage, loaded, T0, 4 * SECOND)).toBe(T0 + 4 * SECOND);
  // 6 s to the end of the first stretch, then the gap is jumped and 4 s more are walked.
  expect(walkThrough(footage, loaded, T0 + 4 * SECOND, 10 * SECOND)).toBe(T0 + MINUTE + 4 * SECOND);
  // A start in a gap begins at the next footage.
  expect(walkThrough(footage, loaded, T0 + 30 * SECOND, 0)).toBe(T0 + MINUTE);
  // Past the last footage known, up to the end of what was loaded, nothing is recorded: beyond, plain time.
  expect(walkThrough(footage, loaded, T0 + 2 * MINUTE - SECOND, 2 * SECOND)).toBe(
    T0 + HOUR + SECOND,
  );
  expect(walkThrough(null, null, T0, 5 * SECOND)).toBe(T0 + 5 * SECOND);
});

test('at 64× the clock moves 64 s a second and a new keyframe shows at the display rate, each after the one before', async () => {
  const stills = stillsEvery(2 * SECOND);
  const { walk, shown, times } = walkWith({ load: stills.load }, T0, 64);

  await vi.advanceTimersByTimeAsync(1000);

  const last = times.at(-1) ?? 0;
  expect(last - T0).toBeGreaterThanOrEqual(63 * SECOND);
  expect(last - T0).toBeLessThanOrEqual(65 * SECOND);
  // About eight pictures a second, each a step of speed × the display interval further on.
  const perSecond = SECOND / WALK_PICTURE_MS;
  expect(shown.length).toBeGreaterThanOrEqual(perSecond - 1);
  expect(shown.length).toBeLessThanOrEqual(perSecond + 1);
  for (let index = 1; index < shown.length; index++) {
    const step = (shown[index]?.atMs ?? 0) - (shown[index - 1]?.atMs ?? 0);
    expect(step).toBe(64 * WALK_PICTURE_MS);
  }
  // Never more than the step and the few after it are asked for at once.
  expect(stills.asked.length).toBeLessThanOrEqual(shown.length + WALK_AHEAD + 1);
  walk.stop();
});

test('a keyframe already on screen is not shown again, and a late answer from before it is dropped', async () => {
  // Keyframes every 10 s at 32×: a step of 4 s, so most steps land on the keyframe shown.
  const slowEven = (at: number) =>
    Math.floor((at - T0) / (32 * WALK_PICTURE_MS)) % 2 === 0 ? 400 : 10;
  const stills = stillsEvery(10 * SECOND, [], slowEven);
  const { walk, shown } = walkWith({ load: stills.load }, T0, 32);

  await vi.advanceTimersByTimeAsync(3000);

  const keyframes = shown.map((each) => each.url);
  expect(new Set(keyframes).size).toBe(keyframes.length);
  const times = shown.map((each) => Number(each.url.split(':')[1]));
  expect(times).toEqual([...times].sort((a, b) => a - b));
  expect(shown.length).toBeGreaterThan(3);
  walk.stop();
});

test('the gaps are skipped: no step is asked for in a gap, and the clock jumps it', async () => {
  const footage = [
    { startMs: T0, endMs: T0 + 20 * SECOND },
    { startMs: T0 + 10 * MINUTE, endMs: T0 + HOUR },
  ];
  const stills = stillsEvery(2 * SECOND, footage);
  const { walk, shown, times } = walkWith(
    {
      load: stills.load,
      footage: () => ({ spans: footage, loaded: { fromMs: T0 - HOUR, toMs: T0 + 2 * HOUR } }),
    },
    T0,
    64,
  );

  await vi.advanceTimersByTimeAsync(1000);

  const inGap = (at: number) => at >= T0 + 20 * SECOND && at < T0 + 10 * MINUTE;
  expect(stills.asked.some(inGap)).toBe(false);
  expect(times.some(inGap)).toBe(false);
  // 64 s of footage: 20 s before the gap and 44 s after it.
  const last = times.at(-1) ?? 0;
  expect(last).toBeGreaterThanOrEqual(T0 + 10 * MINUTE + 43 * SECOND);
  expect(last).toBeLessThanOrEqual(T0 + 10 * MINUTE + 45 * SECOND);
  expect(shown.some((each) => each.atMs >= T0 + 10 * MINUTE)).toBe(true);
  walk.stop();
});

test('paused, the clock stands; a seek shows the keyframe of the new moment, paused or not; a new speed goes on from where it is', async () => {
  const stills = stillsEvery(2 * SECOND);
  const { walk, shown, times } = walkWith({ load: stills.load }, T0, 64);
  await vi.advanceTimersByTimeAsync(500);
  walk.pause();
  const at = walk.timeMs;
  const count = shown.length;
  await vi.advanceTimersByTimeAsync(1000);
  expect(walk.timeMs).toBe(at);
  expect(shown.length).toBe(count);

  walk.seek(T0 + HOUR);
  await vi.advanceTimersByTimeAsync(50);
  expect(shown.at(-1)).toEqual({ url: `still:${String(T0 + HOUR)}`, atMs: T0 + HOUR });
  expect(times.at(-1)).toBe(T0 + HOUR);
  expect(walk.paused).toBe(true);

  walk.resume();
  walk.setSpeed(128);
  await vi.advanceTimersByTimeAsync(1000);
  expect(walk.timeMs - (T0 + HOUR)).toBeGreaterThanOrEqual(127 * SECOND);
  expect(walk.timeMs - (T0 + HOUR)).toBeLessThanOrEqual(129 * SECOND);
  walk.stop();
});

test('the walk hands back at the live edge: at now, or where the segment is still being written', async () => {
  const stills = stillsEvery(2 * SECOND);
  const now = Date.now();
  const first = walkWith({ load: stills.load }, now - 30 * SECOND, 64);
  await vi.advanceTimersByTimeAsync(1000);
  expect(first.edges).toHaveLength(1);
  expect(first.edges[0]).toBeLessThanOrEqual(Date.now());
  expect(first.walk.timeMs).toBeLessThanOrEqual(Date.now());

  const writing = walkWith(
    {
      load: (atMs) =>
        Promise.resolve<StillResult>(
          atMs >= T0 + 16 * SECOND
            ? { kind: 'none', reason: 'not-yet' }
            : { kind: 'picture', url: `still:${String(atMs)}`, keyframeAt: atMs },
        ),
    },
    T0,
    32,
  );
  await vi.advanceTimersByTimeAsync(1000);
  expect(writing.edges).toEqual([T0 + 16 * SECOND]);
  writing.walk.stop();
});

test('stopped, nothing more is asked or shown', async () => {
  const stills = stillsEvery(2 * SECOND);
  const { walk, shown } = walkWith({ load: stills.load }, T0, 64);
  await vi.advanceTimersByTimeAsync(300);
  walk.stop();
  const asked = stills.asked.length;
  const count = shown.length;
  await vi.advanceTimersByTimeAsync(2000);
  expect(stills.asked.length).toBe(asked);
  expect(shown.length).toBe(count);
});

test('a 64× walk of a minute keeps its pictures to itself: a strip picture cached before is still cached, and the walk never holds more than its bound', async () => {
  let made = 0;
  const live = new Set<string>();
  vi.stubGlobal(
    'URL',
    Object.assign(URL, {
      createObjectURL: () => {
        made += 1;
        const url = `blob:still-${String(made)}`;
        live.add(url);
        return url;
      },
      revokeObjectURL: (url: string) => {
        live.delete(url);
      },
    }),
  );
  const fetchStill: StillFetch = (url) => {
    const at = Number(new URL(url, 'http://box.invalid/').searchParams.get('at'));
    return Promise.resolve({
      status: 200,
      headers: { get: (name) => (name === STILL_AT_HEADER ? String(at - (at % 2000)) : null) },
      blob: () => Promise.resolve(new Blob(['jpeg'])),
    });
  };
  const loader = new StillLoader({ fetch: fetchStill });
  const strip = '/api/devices/gate/footage/still?at=1&stream=sub';
  const asking = loader.load(strip, new AbortController().signal);
  await vi.advanceTimersByTimeAsync(10);
  const before = await asking;
  if (before.kind !== 'picture') throw new Error('The strip picture was not made.');

  const pictures = new WalkPictures();
  let most = 0;
  let shows = 0;
  const { walk } = walkWith(
    {
      load: async (atMs, signal) => {
        const result = await loader.loadOwn(
          `/api/devices/gate/footage/still?at=${String(atMs)}&stream=sub`,
          signal,
        );
        if (result.kind === 'picture') pictures.add(result.url);
        most = Math.max(most, pictures.size);
        return result;
      },
      onPicture: (url) => {
        shows += 1;
        pictures.show(url);
      },
    },
    T0,
    64,
  );

  await vi.advanceTimersByTimeAsync(60_000);
  walk.stop();

  expect(shows).toBeGreaterThan(STILL_URLS_KEPT);
  expect(loader.has(strip)).toBe(true);
  expect(most).toBeLessThanOrEqual(WALK_PICTURES_KEPT);
  // Alive: the strip's picture and the walk's own few, which go when the walk lets go of them.
  expect(live.size).toBeLessThanOrEqual(WALK_PICTURES_KEPT + 1);
  pictures.clear();
  expect([...live]).toEqual([before.url]);
  vi.unstubAllGlobals();
});

test('the steps asked ahead are read at each tick: more for keyframes decoded here, the stills’ two otherwise', async () => {
  const stills = stillsEvery(2 * SECOND);
  let ahead = WALK_AHEAD_DECODED;
  const { walk } = walkWith({ load: stills.load, ahead: () => ahead }, T0, 64);
  await vi.advanceTimersByTimeAsync(WALK_PICTURE_MS);
  const step = 64 * WALK_PICTURE_MS;
  expect(Math.max(...stills.asked) - T0).toBe((1 + WALK_AHEAD_DECODED) * step);

  // The camera went back to its stills: no step further ahead than the stills' two is asked.
  ahead = WALK_AHEAD;
  const furthest = Math.max(...stills.asked);
  await vi.advanceTimersByTimeAsync(WALK_PICTURE_MS);
  expect(Math.max(...stills.asked)).toBe(furthest);
  walk.stop();
});
