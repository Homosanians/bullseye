import { describe, expect, test } from 'vitest';
import { shadeSpans } from '../scrollerTrack';
import { lowQualityBands } from './lowQualityBands';

const MIN = 60_000;
const span = (from: number, to: number) => ({ startMs: from * MIN, endMs: to * MIN });

describe('lowQualityBands', () => {
  test('bandsWhereSubWithoutMain', () => {
    const main = [span(0, 10), span(20, 30)];
    const sub = [span(0, 40)];
    expect(lowQualityBands(main, sub, true)).toEqual([span(10, 20), span(30, 40)]);
  });

  test('noBandsWhenMainNotRecorded', () => {
    expect(lowQualityBands([], [span(0, 40)], false)).toEqual([]);
  });

  test('the track draws a camera that records only its sub stream as recorded, not as low quality', () => {
    const shades = shadeSpans({ main: [], sub: [span(0, 40)], single: false, mainRecorded: false });
    expect(shades).toEqual({ full: [span(0, 40)], low: [] });
  });

  test('the track keeps its low quality shade by default', () => {
    expect(shadeSpans({ main: [span(0, 10)], sub: [span(0, 20)], single: false })).toEqual({
      full: [span(0, 10)],
      low: [span(10, 20)],
    });
  });
});
