import { afterEach, expect, test } from 'vitest';
import type { Coverage } from '../api/types';
import { gridCoverageId } from './gridCoverage';
import {
  LIVE_EDGE_SLACK_MS,
  liveFramesMark,
  liveFramesOf,
  resetLiveFrames,
  withLiveEdge,
  type LiveFrames,
} from './liveEdge';
import type { LoadedCoverage } from './nextFootage';

const T = Date.parse('2026-11-03T12:00:00Z');
const SECOND = 1000;
const iso = (ms: number) => new Date(ms).toISOString();

afterEach(() => {
  resetLiveFrames();
});

/** A camera recording both streams from an hour ago up to `endMs`, asked at `askedMs`. */
function answer(endMs: number, askedMs: number, deviceId = 'gate'): LoadedCoverage {
  const ranges = [
    { start: iso(T - 3_600_000), end: iso(T - 1_800_000) },
    { start: iso(T - 1_700_000), end: iso(endMs) },
  ];
  const value: Coverage = {
    streams: [
      { role: 'main', ranges },
      { role: 'sub', ranges },
    ],
    drops: [],
  };
  return { deviceId, fromMs: T - 3_600_000, toMs: T + 60 * SECOND, askedMs, value };
}

const endOf = (loaded: LoadedCoverage, role: 'main' | 'sub' = 'main') =>
  Date.parse(loaded.value.streams.find((stream) => stream.role === role)?.ranges.at(-1)?.end ?? '');

const frames =
  (sinceMs: number, untilMs: number | null = null) =>
  (): LiveFrames => ({
    sinceMs,
    untilMs,
  });

test('while the live picture receives frames, the newest stretch runs from the box’s last end on to now', () => {
  const loaded = answer(T - 2 * SECOND, T);
  const now = T + 45 * SECOND;
  const edged = withLiveEdge(loaded, now, undefined, frames(T - 30 * SECOND));
  expect(endOf(edged, 'main')).toBe(now);
  expect(endOf(edged, 'sub')).toBe(now);
  // Older footage is the box's, untouched, and the range held reaches the new end.
  expect(edged.value.streams[0]?.ranges[0]).toEqual(loaded.value.streams[0]?.ranges[0]);
  expect(edged.toMs).toBeGreaterThanOrEqual(now);
});

test('frames that stopped draw the stretch only up to where they stopped', () => {
  const edged = withLiveEdge(
    answer(T - 2 * SECOND, T),
    T + 45 * SECOND,
    undefined,
    frames(T - 30 * SECOND, T + 20 * SECOND),
  );
  expect(endOf(edged)).toBe(T + 20 * SECOND);
});

test('a stream that was not recording when the box was asked stays as the box said, frames or not', () => {
  const loaded = answer(T - LIVE_EDGE_SLACK_MS - SECOND, T);
  expect(withLiveEdge(loaded, T + 45 * SECOND, undefined, frames(T - 60 * SECOND))).toBe(loaded);
});

test('frames that began long after the box’s last end say nothing of the time between', () => {
  const loaded = answer(T - 2 * SECOND, T);
  expect(withLiveEdge(loaded, T + 45 * SECOND, undefined, frames(T + 30 * SECOND))).toBe(loaded);
});

test('without frames, or without the time of the ask, the coverage is the box’s', () => {
  const loaded = answer(T - 2 * SECOND, T);
  expect(withLiveEdge(loaded, T + 45 * SECOND, undefined, () => undefined)).toBe(loaded);
  const unasked = { ...loaded, askedMs: undefined };
  expect(withLiveEdge(unasked, T + 45 * SECOND, undefined, frames(T - 30 * SECOND))).toBe(unasked);
});

test('the box’s next answer wins: a stream it says stopped is not drawn on by the live picture', () => {
  const live = frames(T - 30 * SECOND);
  expect(endOf(withLiveEdge(answer(T - 2 * SECOND, T), T + 50 * SECOND, undefined, live))).toBe(
    T + 50 * SECOND,
  );
  // Asked again a minute on: recording stopped at T + 5 s, though the picture still plays.
  const next = answer(T + 5 * SECOND, T + 60 * SECOND);
  expect(endOf(withLiveEdge(next, T + 70 * SECOND, undefined, live))).toBe(T + 5 * SECOND);
});

test('the grid draws each camera on by its own frames, and the union with them', () => {
  const gate = answer(T - 2 * SECOND, T, 'gate');
  const yard = answer(T - 2 * SECOND, T, 'yard');
  const loaded: LoadedCoverage = {
    ...gate,
    deviceId: gridCoverageId(['gate', 'yard']),
    each: [gate, yard],
  };
  const now = T + 40 * SECOND;
  const edged = withLiveEdge(
    loaded,
    now,
    [
      { id: 'gate', streams: ['main', 'sub'] },
      { id: 'yard', streams: ['main', 'sub'] },
    ],
    (id) => (id === 'yard' ? { sinceMs: T - 30 * SECOND, untilMs: null } : undefined),
  );
  expect(endOf(edged.each?.[0] as LoadedCoverage)).toBe(T - 2 * SECOND);
  expect(endOf(edged.each?.[1] as LoadedCoverage)).toBe(now);
  expect(endOf(edged)).toBe(now);
});

test('a camera is receiving while any of its tiles is, and from when the first began', () => {
  let now = T;
  const clock = () => now;
  const stage = liveFramesMark('gate', clock);
  const thumb = liveFramesMark('gate', clock);
  stage.receiving(true);
  now += 5 * SECOND;
  thumb.receiving(true);
  stage.receiving(false);
  expect(liveFramesOf('gate')).toMatchObject({ sinceMs: T, untilMs: null });
  now += 5 * SECOND;
  thumb.receiving(false);
  expect(liveFramesOf('gate')).toMatchObject({ sinceMs: T, untilMs: T + 10 * SECOND });
  // Frames again after a break: a new stretch.
  now += 5 * SECOND;
  stage.receiving(true);
  expect(liveFramesOf('gate')).toMatchObject({ sinceMs: T + 15 * SECOND, untilMs: null });
});
