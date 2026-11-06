import { afterEach, expect, test } from 'vitest';
import type { Coverage } from '../api/types';
import { gridCoverageId } from './gridCoverage';
import {
  LIVE_EDGE_HOLD_MS,
  LIVE_EDGE_SLACK_MS,
  liveFramesMark,
  liveFramesOf,
  recordedFramesOf,
  resetLiveFrames,
  withLiveEdge,
  type LiveFrames,
} from './liveEdge';
import type { LoadedCoverage } from './nextFootage';
import { noteRecording, resetRecordingWords } from './recordingWords';

const T = Date.parse('2026-11-03T12:00:00Z');
const SECOND = 1000;
const iso = (ms: number) => new Date(ms).toISOString();

afterEach(() => {
  resetLiveFrames();
  resetRecordingWords();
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

test('without frames or a recording, or without the time of the ask, the coverage is the box’s', () => {
  const loaded = answer(T - 2 * SECOND, T);
  const none = () => undefined;
  expect(withLiveEdge(loaded, T + 45 * SECOND, undefined, none, none)).toBe(loaded);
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
    () => undefined,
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

test('with no live picture, a stream the box was recording when asked runs on to now, for a while', () => {
  const none = () => undefined;
  const loaded = answer(T - 2 * SECOND, T);
  expect(endOf(withLiveEdge(loaded, T + 20 * SECOND, undefined, none))).toBe(T + 20 * SECOND);
  // Not past the hold: a box that stopped answering does not have the line run on for ever.
  expect(endOf(withLiveEdge(loaded, T + 10 * 60 * SECOND, undefined, none))).toBe(
    T + LIVE_EDGE_HOLD_MS,
  );
  // A stream whose footage ended well before the ask was not recording: it is not drawn on.
  const stopped = answer(T - 60 * SECOND, T);
  expect(withLiveEdge(stopped, T + 20 * SECOND, undefined, none)).toBe(stopped);
});

test('the socket’s word of a stop ends the line where the camera stopped; a start after the ask draws nothing', () => {
  const none = () => undefined;
  const loaded = answer(T - 2 * SECOND, T);
  // Heard by this browser 8 s after the ask; the box's own time is another clock.
  const said = (state: 'started' | 'stopped', boxMs: number, heardMs: number) => {
    noteRecording({ cameraId: 'gate', role: 'main', state, at: iso(boxMs) }, heardMs);
  };
  said('stopped', T + 8 * SECOND, T + 8 * SECOND);
  expect(endOf(withLiveEdge(loaded, T + 30 * SECOND, undefined, none), 'main')).toBe(
    T + 8 * SECOND,
  );
  said('started', T + 20 * SECOND, T + 20 * SECOND);
  expect(recordedFramesOf('gate', 'main', T).sinceMs).toBe(T + 20 * SECOND);
  expect(endOf(withLiveEdge(loaded, T + 30 * SECOND, undefined, none), 'main')).toBe(
    T - 2 * SECOND,
  );
  // An older word than the one held changes nothing.
  said('stopped', T + 10 * SECOND, T + 25 * SECOND);
  expect(recordedFramesOf('gate', 'main', T).sinceMs).toBe(T + 20 * SECOND);
});

test('a word is one stream’s: the sub stream stopping leaves the main stream’s line running', () => {
  const none = () => undefined;
  const loaded = answer(T - 2 * SECOND, T);
  noteRecording(
    { cameraId: 'gate', role: 'sub', state: 'stopped', at: iso(T + 5 * SECOND) },
    T + 5 * SECOND,
  );
  const edged = withLiveEdge(loaded, T + 30 * SECOND, undefined, none);
  expect(endOf(edged, 'main')).toBe(T + 30 * SECOND);
  expect(endOf(edged, 'sub')).toBe(T + 5 * SECOND);
});

test('the box’s clock does not count: a word is placed by when this browser heard it', () => {
  const none = () => undefined;
  const loaded = answer(T - 2 * SECOND, T);
  // The box's clock runs ten minutes ahead; the stop was heard 6 s after the ask.
  noteRecording(
    { cameraId: 'gate', role: 'main', state: 'stopped', at: iso(T + 10 * 60 * SECOND) },
    T + 6 * SECOND,
  );
  expect(endOf(withLiveEdge(loaded, T + 30 * SECOND, undefined, none), 'main')).toBe(
    T + 6 * SECOND,
  );
});
