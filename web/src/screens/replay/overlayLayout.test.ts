import { expect, test } from 'vitest';
import type { TraceBox, TraceRecord } from '../../api/types';
import { frameBoxes } from './overlayLayout';
import { ReplayTrace } from './replayTrace';

const T0 = Date.UTC(2026, 10, 9, 12, 0, 0);

const box = (x1: number, score: number, label: string, code: string, track = 0): TraceBox => ({
  x1,
  y1: 0.3,
  x2: x1 + 0.1,
  y2: 0.6,
  score,
  label,
  code,
  track,
});

/** One frame: a kept person on track 1, and a weak person judged by both trackers (a twin). */
function frame() {
  const kept = box(0.1, 0.7, 'person', 'matched_high', 1);
  const faint = box(0.5, 0.3, 'person', '');
  const records: TraceRecord[] = [
    { atMs: T0, stage: 'detector', code: 'detected', value: 0.7, line: 0.5, boxes: [kept, faint] },
    { atMs: T0, stage: 'tracker', code: 'matched_high', track: 1, boxes: [kept] },
    {
      atMs: T0,
      stage: 'tracker',
      code: 'unmatched_low',
      boxes: [{ ...faint, code: 'unmatched_low' }],
    },
    {
      atMs: T0,
      stage: 'weak_tracker',
      code: 'started',
      weak: true,
      boxes: [{ ...faint, code: 'started', track: 2 }],
    },
  ];
  const trace = new ReplayTrace('sub', null);
  trace.add(records, T0 + 100);
  const found = trace.at(T0, 'sub');
  if (found === null) throw new Error('No frame');
  return found;
}

test('a weak twin is drawn once: the weak verdict with its layer on, the dashed one with it off', () => {
  const off = frameBoxes(frame());
  expect(off.map((one) => [one.kind, one.code])).toEqual([
    ['kept', 'matched_high'],
    ['dropped', 'unmatched_low'],
  ]);

  const on = frameBoxes(frame(), { weak: true });
  expect(on.map((one) => [one.kind, one.code, one.track])).toEqual([
    ['kept', 'matched_high', 1],
    ['weak', 'started', 2],
  ]);
});

test('a box keeps its key from what it is, not from its place in the list', () => {
  const keys = frameBoxes(frame(), { weak: true }).map((one) => one.key);
  expect(keys).toEqual(['track-1', 'weak-2']);
  const dropped = frameBoxes(frame()).find((one) => one.kind === 'dropped');
  expect(dropped?.key).toBe('dropped-person-0.5-0.3-0.6-0.6');
  expect(new Set(keys).size).toBe(keys.length);
});
