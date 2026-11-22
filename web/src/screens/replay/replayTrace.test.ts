import { expect, test } from 'vitest';
import type { TraceRecord } from '../../api/types';
import { ReplayTrace, alignmentNote, traceToPlayerMs } from './replayTrace';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);

/** A decoded frame with its gate, every 100 ms from `fromMs`. */
function frames(fromMs: number, count: number): TraceRecord[] {
  return Array.from({ length: count }, (_, index) => [
    { atMs: fromMs + index * 100, stage: 'decode', code: 'decoded' },
    { atMs: fromMs + index * 100, stage: 'gate', code: index % 2 === 0 ? 'motion' : 'rate' },
  ]).flat();
}

test('a trace time maps to the main player by the offset', () => {
  // main = sub + offset.
  expect(traceToPlayerMs(T0, 'sub', 'main', 250)).toBe(T0 + 250);
  expect(traceToPlayerMs(T0, 'sub', 'sub', 250)).toBe(T0);
  expect(traceToPlayerMs(T0, 'main_scaled', 'sub', 250)).toBe(T0 - 250);
  expect(traceToPlayerMs(T0, 'main_full', 'main', 250)).toBe(T0);

  const trace = new ReplayTrace('sub', 250);
  trace.add(frames(T0, 10), T0 + 1000);
  expect(trace.at(T0 + 250 + 300, 'main')?.atMs).toBe(T0 + 300);
  expect(trace.at(T0 + 300, 'sub')?.atMs).toBe(T0 + 300);
  expect(trace.series('main').gate[0]?.fromMs).toBe(T0 + 250);
  expect(trace.alignmentNote('main')).toBeNull();
});

test('an unmeasured offset draws at zero and says so', () => {
  expect(traceToPlayerMs(T0, 'sub', 'main', null)).toBe(T0);
  expect(alignmentNote('sub', 'main', null)).toBe('offset_unmeasured');
  // The player shows the stream read: nothing to align.
  expect(alignmentNote('sub', 'sub', null)).toBeNull();
  expect(alignmentNote('main_scaled', 'main', null)).toBeNull();

  const trace = new ReplayTrace('sub', null);
  trace.add(frames(T0, 5), T0 + 500);
  expect(trace.at(T0 + 200, 'main')?.atMs).toBe(T0 + 200);
  expect(trace.alignmentNote('main')).toBe('offset_unmeasured');
});

test('the nearest frame within half an interval is found, and none past it', () => {
  const trace = new ReplayTrace('sub', 0);
  trace.add(frames(T0, 10), T0 + 1000);
  expect(trace.at(T0 + 340, 'sub')?.atMs).toBe(T0 + 300);
  expect(trace.at(T0 + 360, 'sub')?.atMs).toBe(T0 + 400);
  expect(trace.at(T0 + 900 + 50, 'sub')?.atMs).toBe(T0 + 900);
  // Past half an interval from the last frame, and before the first: none.
  expect(trace.at(T0 + 900 + 51, 'sub')).toBeNull();
  expect(trace.at(T0 - 51, 'sub')).toBeNull();
  expect(new ReplayTrace().at(T0, 'sub')).toBeNull();
});

test('a frame gathers its records by stage', () => {
  const trace = new ReplayTrace('sub', 0);
  const box = { x1: 0, y1: 0, x2: 0.1, y2: 0.2, score: 0.4, label: 'person', code: '', track: 0 };
  trace.add([
    { atMs: T0, stage: 'decode', code: 'decoded' },
    { atMs: T0, stage: 'motion', code: 'active', value: 0.05, line: 0.02 },
    { atMs: T0, stage: 'gate', code: 'motion' },
    { atMs: T0, stage: 'detector', code: 'detected', value: 0.4, line: 0.5, boxes: [box] },
    { atMs: T0, stage: 'filter', code: 'too_small', boxes: [box] },
    { atMs: T0, stage: 'tracker', code: 'unmatched_low', boxes: [box] },
    { atMs: T0, stage: 'weak_tracker', code: 'started', weak: true, boxes: [box] },
    { atMs: T0, stage: 'track', code: 'held', track: 1, hold: 'not_moved' },
    { atMs: T0, stage: 'zone', code: 'entered', track: 1, zoneId: 'z1' },
    { atMs: T0, stage: 'plates', code: 'read' },
  ]);
  const frame = trace.at(T0, 'sub');
  expect(frame?.decoded).toBe(true);
  expect(frame?.motion?.value).toBe(0.05);
  expect(frame?.gate?.code).toBe('motion');
  expect(frame?.detector?.boxes).toHaveLength(1);
  expect(frame?.dropped.map((one) => one.code)).toEqual(['too_small']);
  expect(frame?.tracker.map((one) => one.code)).toEqual(['unmatched_low']);
  expect(frame?.weakTracker.map((one) => one.code)).toEqual(['started']);
  expect(frame?.tracks.map((one) => one.hold)).toEqual(['not_moved']);
  expect(frame?.zones.map((one) => one.zoneId)).toEqual(['z1']);
  // A stage this build does not know is kept, and drawn nowhere.
  expect(frame?.records).toHaveLength(10);
});

test('the strip series fills in as batches arrive', () => {
  const trace = new ReplayTrace('sub', 0);
  expect(trace.series().reachedMs).toBeNull();
  expect(trace.series().gate).toEqual([]);

  trace.add(
    [
      ...frames(T0, 10),
      { atMs: T0, stage: 'motion', code: 'active', value: 0.04, line: 0.02 },
      { atMs: T0, stage: 'detector', code: 'detected', value: 0.55, line: 0.6 },
      { atMs: T0, stage: 'tracker', code: 'started', track: 0 },
      { atMs: T0 + 600, stage: 'track', code: 'confirmed', track: 1, hold: 'none' },
      { atMs: T0 + 800, stage: 'track', code: 'held', track: 1, hold: 'not_moved' },
    ],
    T0 + 1000,
  );
  const first = trace.series();
  expect(first.reachedMs).toBe(T0 + 1000);
  expect(first.motion).toEqual([{ atMs: T0, share: 0.04, wake: 0.02, state: 'active' }]);
  expect(first.detector).toEqual([{ atMs: T0, best: 0.55, label: null, least: 0.6 }]);
  // Alternate frames are due and not: one run each.
  expect(first.gate.slice(0, 2)).toEqual([
    { fromMs: T0, toMs: T0 + 100, cause: 'motion', due: true },
    { fromMs: T0 + 100, toMs: T0 + 200, cause: 'rate', due: false },
  ]);
  expect(first.tracks).toEqual([
    {
      track: 1,
      weak: false,
      fromMs: T0 + 600,
      toMs: T0 + 800,
      confirmedMs: T0 + 600,
      reportedMs: null,
      holds: ['not_moved'],
      endedAs: null,
      label: null,
      scores: [],
      zones: [],
    },
  ]);

  // A gap of 2.1 s after the last frame (its record sits there), then frames again; the track is
  // reported and ends.
  trace.add(
    [
      { atMs: T0 + 900, stage: 'gap', code: 'no_footage', value: 2.1 },
      ...frames(T0 + 3000, 10),
      { atMs: T0 + 3100, stage: 'track', code: 'reported', track: 1, hold: 'none' },
      { atMs: T0 + 3500, stage: 'track', code: 'ended', track: 1, hold: 'none' },
    ],
    T0 + 4000,
  );
  const second = trace.series();
  expect(second).not.toBe(first);
  expect(second.reachedMs).toBe(T0 + 4000);
  expect(second.gaps).toEqual([{ fromMs: T0 + 900, toMs: T0 + 3000 }]);
  // The last frame before the gap is still that frame.
  expect(trace.at(T0 + 900, 'sub')?.decoded).toBe(true);
  expect(second.gate.length).toBeGreaterThan(first.gate.length);
  expect(second.tracks[0]).toMatchObject({
    reportedMs: T0 + 3100,
    toMs: T0 + 3500,
    endedAs: 'ended',
  });
  // Nothing new: the same series.
  expect(trace.series()).toBe(second);
});

test('a gap is as long as its record says, from the last frame before it', () => {
  const trace = new ReplayTrace('sub', 0);
  trace.add(
    [...frames(T0, 3), { atMs: T0 + 200, stage: 'gap', code: 'no_footage', value: 5 }],
    T0 + 9000,
  );
  expect(trace.gaps()).toEqual([{ fromMs: T0 + 200, toMs: T0 + 5200 }]);
});

test('a gap without its length runs to how far the replay reached', () => {
  const trace = new ReplayTrace('sub', 0);
  trace.add([...frames(T0, 3), { atMs: T0 + 300, stage: 'gap', code: 'no_footage' }], T0 + 2000);
  expect(trace.gaps()).toEqual([{ fromMs: T0 + 300, toMs: T0 + 2000 }]);
  expect(trace.at(T0 + 1000, 'sub')).toBeNull();
});

test("a track's series holds its label, its score on each frame, and the zones it entered", () => {
  const trace = new ReplayTrace('sub', 0);
  const person = (score: number) => ({
    x1: 0.1,
    y1: 0.1,
    x2: 0.2,
    y2: 0.4,
    score,
    label: 'person',
    code: 'matched_high',
    track: 2,
  });
  trace.add([
    { atMs: T0, stage: 'tracker', code: 'matched_high', track: 2, boxes: [person(0.61)] },
    { atMs: T0 + 200, stage: 'tracker', code: 'matched_high', track: 2, boxes: [person(0.74)] },
    { atMs: T0 + 200, stage: 'zone', code: 'entered', track: 2, zoneId: 'z1' },
    { atMs: T0 + 400, stage: 'zone', code: 'left', track: 2, zoneId: 'z1' },
    { atMs: T0 + 600, stage: 'zone', code: 'entered', track: 2, zoneId: 'z1' },
  ]);
  expect(trace.series().tracks[0]).toMatchObject({
    label: 'person',
    scores: [
      { atMs: T0, score: 0.61 },
      { atMs: T0 + 200, score: 0.74 },
    ],
    zones: [{ zoneId: 'z1', atMs: T0 + 200 }],
  });
});
