import { expect, test } from 'vitest';
import type { BoxEventModel } from '../../api/types';
import { detailLine } from './OfflineBands';
import { gapLabel, mergeGaps } from './gapBands';
import { bandOf, CAMERA_OFFLINE_LABEL, type OfflineBand } from './useOfflineBands';

const MINUTE = 60_000;
/** 21:00 on the day of the owner's report, as the minute it is. */
const AT = Date.parse('2026-11-04T21:00:00Z');
const at = (minutes: number) => AT + minutes * MINUTE;

const server = (
  id: string,
  from: number,
  to: number,
  label = 'Server restarting',
): OfflineBand => ({
  id,
  startMs: at(from),
  endMs: at(to),
  label,
  kind: 'bullseye',
  detail: label === 'Server restarting' ? 'Server restarted' : label,
});
const camera = (id: string, from: number, to: number): OfflineBand => ({
  id,
  startMs: at(from),
  endMs: at(to),
  label: CAMERA_OFFLINE_LABEL,
  kind: 'camera',
  detail: CAMERA_OFFLINE_LABEL,
});
const words = (ms: number) => new Date(ms).toISOString().slice(11, 16);

test("the owner's gap: two restarts inside a disconnect are one gap, labelled by the disconnect", () => {
  // The camera was away 21:20–21:46; the server restarted at 21:28 and 21:31.
  const gaps = mergeGaps([server('s1', 28, 29), camera('c1', 20, 46), server('s2', 31, 32)]);
  expect(gaps).toHaveLength(1);
  const [gap] = gaps;
  expect(gap?.label).toBe('Camera disconnected');
  expect(gap?.kind).toBe('camera');
  expect([gap?.startMs, gap?.endMs]).toEqual([at(20), at(46)]);
  // What happened, oldest first, with times.
  expect(gap?.details?.map((detail) => detailLine(detail, words))).toEqual([
    '21:20–21:46 Camera disconnected',
    '21:28–21:29 Server restarted',
    '21:31–21:32 Server restarted',
  ]);
});

test('a gap of the server alone is labelled by the server', () => {
  expect(gapLabel([server('s1', 0, 5), server('s2', 4, 30, 'Server updating')])).toEqual({
    label: 'Server updating',
    kind: 'bullseye',
  });
});

test('a gap of the camera alone is labelled by the camera', () => {
  expect(gapLabel([camera('c1', 0, 10), camera('c2', 5, 20)])).toEqual({
    label: CAMERA_OFFLINE_LABEL,
    kind: 'camera',
  });
});

test('a disconnect over part of the gap: the cause that covers more of it', () => {
  // The server was down 21:00–21:30; the camera only 21:25–21:35: the server explains more.
  expect(gapLabel([server('s1', 0, 30), camera('c1', 25, 35)]).label).toBe('Server restarting');
  // The camera away 21:00–21:40, the server 21:35–21:45: the camera explains more.
  expect(gapLabel([camera('c1', 0, 40), server('s1', 35, 45)]).label).toBe(CAMERA_OFFLINE_LABEL);
});

test('bands apart stay gaps of their own, newest first, each with itself as its detail', () => {
  const gaps = mergeGaps([camera('c1', 0, 10), server('s1', 20, 25)]);
  expect(gaps.map((gap) => gap.id)).toEqual(['s1', 'c1']);
  expect(gaps.map((gap) => gap.details?.length)).toEqual([1, 1]);
});

const outage = (reason: string, end: string | null): BoxEventModel => ({
  id: 'o1',
  source: 'system',
  kind: 'bullseye_offline',
  cameraId: null,
  severity: 'error',
  start: new Date(at(0)).toISOString(),
  end,
  message: 'Bullseye was down.',
  reason,
});

test('a stop that came back is a restart, an update is an update, and a stop still open is stopped', () => {
  const back = new Date(at(2)).toISOString();
  expect(bandOf(outage('stopped', back), null, at(5))?.label).toBe('Server restarting');
  expect(bandOf(outage('stopped', back), null, at(5))?.detail).toBe('Server restarted');
  expect(bandOf(outage('updated', back), null, at(5))?.label).toBe('Server updating');
  expect(bandOf(outage('stopped', null), null, at(5))?.label).toBe('Server stopped');
  expect(bandOf(outage('lost_power', back), null, at(5))?.label).toBe('Lost power');
});
