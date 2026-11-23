import { describe, expect, test } from 'vitest';
import type { Coverage, StreamRole } from '../api/types';
import { toSpans } from '../video/playbackSchedule';
import { footageAtIn, unionCoverage, type CameraCoverage } from './gridCoverage';
import { trackStateAt } from './scrollerLoading';
import { qualitiesOf, shadeSpans } from './scrollerTrack';

const T = Date.parse('2026-10-13T09:00:00Z');
const MIN = 60_000;
const iso = (minute: number) => new Date(T + minute * MIN).toISOString();

const coverage = (
  main: [number, number][],
  sub: [number, number][],
  drops: Coverage['drops'] = [],
): Coverage => ({
  streams: [
    { role: 'main', ranges: main.map(([a, b]) => ({ start: iso(a), end: iso(b) })) },
    { role: 'sub', ranges: sub.map(([a, b]) => ({ start: iso(a), end: iso(b) })) },
  ],
  drops,
});

const both: StreamRole[] = ['main', 'sub'];
const spansOf = (union: Coverage, role: StreamRole) =>
  toSpans(union.streams.find((stream) => stream.role === role)?.ranges ?? []).map((span) => [
    (span.startMs - T) / MIN,
    (span.endMs - T) / MIN,
  ]);

describe('the union of the cameras’ coverage', () => {
  test('is drawn where at least one camera has footage', () => {
    const cameras: CameraCoverage[] = [
      { id: 'a', roles: both, coverage: coverage([[0, 10]], [[0, 10]]) },
      { id: 'b', roles: both, coverage: coverage([[20, 30]], [[20, 30]]) },
    ];

    const union = unionCoverage(cameras);

    expect(spansOf(union, 'main')).toEqual([
      [0, 10],
      [20, 30],
    ]);
  });

  test('merges overlapping and touching footage into one stretch', () => {
    const union = unionCoverage([
      { id: 'a', roles: both, coverage: coverage([[0, 10]], [[0, 10]]) },
      { id: 'b', roles: both, coverage: coverage([[5, 15]], [[5, 15]]) },
      { id: 'c', roles: both, coverage: coverage([[15, 20]], [[15, 20]]) },
    ]);

    expect(spansOf(union, 'main')).toEqual([[0, 20]]);
  });

  test('shades a stretch full where any camera has the best quality, low where only low quality is kept', () => {
    const union = unionCoverage([
      // Minutes 0-10 high and low; 10-20 low only.
      { id: 'a', roles: both, coverage: coverage([[0, 10]], [[0, 20]]) },
      // Minutes 15-25 low only, another camera.
      { id: 'b', roles: both, coverage: coverage([], [[15, 25]]) },
      // Minutes 22-30: this one has high quality.
      { id: 'c', roles: both, coverage: coverage([[22, 30]], [[22, 30]]) },
    ]);
    const q = qualitiesOf(union, both);
    const at = (minute: number) => trackStateAt(q, T + minute * MIN);

    expect(at(5)).toBe('full');
    expect(at(12)).toBe('low');
    expect(at(18)).toBe('low');
    expect(at(23)).toBe('full');
    expect(at(40)).toBe('nothing');
    const { full, low } = shadeSpans(q);
    expect(full.length + low.length).toBeGreaterThan(0);
  });

  test('counts all the footage of a camera that records only its sub stream as its best quality', () => {
    const union = unionCoverage([
      // Minutes 0-10: a camera set to record its sub stream only.
      { id: 'a', roles: both, mainRecorded: false, coverage: coverage([], [[0, 10]]) },
      // Minutes 20-30: another camera's main stream is missing there.
      { id: 'b', roles: both, coverage: coverage([], [[20, 30]]) },
    ]);
    const at = (minute: number) => trackStateAt(qualitiesOf(union, both), T + minute * MIN);

    expect(at(5)).toBe('full');
    expect(at(25)).toBe('low');
  });

  test('counts all the footage of a camera with one stream as its best quality', () => {
    const one = coverage([], [[0, 10]]);
    const union = unionCoverage([{ id: 'a', roles: ['sub'], coverage: one }]);

    expect(trackStateAt(qualitiesOf(union, both), T + 5 * MIN)).toBe('full');
  });

  test('keeps the lost footage of every camera', () => {
    const drop = (role: StreamRole, a: number, b: number) => ({
      role,
      start: iso(a),
      end: iso(b),
      cause: 'writerBehind',
    });

    const union = unionCoverage([
      { id: 'a', roles: both, coverage: coverage([], [], [drop('main', 1, 2)]) },
      { id: 'b', roles: both, coverage: coverage([], [], [drop('sub', 30, 31)]) },
    ]);

    expect(union.drops).toHaveLength(2);
  });

  test('of no cameras is empty', () => {
    expect(spansOf(unionCoverage([]), 'main')).toEqual([]);
  });
});

describe('footage of one camera at a moment', () => {
  test('is there inside a range of either stream, and not at its end', () => {
    const one = coverage([[0, 10]], [[0, 10]]);

    expect(footageAtIn(one, T + 5 * MIN)).toBe(true);
    expect(footageAtIn(one, T + 10 * MIN)).toBe(false);
    expect(footageAtIn(one, T - MIN)).toBe(false);
  });
});
