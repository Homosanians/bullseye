import { expect, test } from 'vitest';
import { holeEnd, inBriefHole, inStall, STALL_MAX_MS, worthFilling } from './holeFill';
import { closeSmallHoles, trackBars, type Qualities } from './scrollerTrack';

const span = (startMs: number, endMs: number) => ({ startMs, endMs });

/** Main has a hole from 10 000 to 11 500; sub has none. */
const stalled: Qualities = {
  main: [span(0, 10_000), span(11_500, 60_000)],
  sub: [span(0, 60_000)],
  single: false,
};

test('a moment in a hole of main that sub covers ends where main starts again', () => {
  expect(holeEnd(stalled, 10_200)).toBe(11_500);
  expect(holeEnd(stalled, 9_999)).toBeNull();
  expect(holeEnd(stalled, 11_500)).toBeNull();
});

test('where sub has no footage either, there is no hole to fill', () => {
  const both: Qualities = { ...stalled, sub: [span(0, 10_000), span(11_500, 60_000)] };
  expect(holeEnd(both, 10_200)).toBeNull();
});

test('a camera with one stream has nothing to fill from', () => {
  expect(holeEnd({ ...stalled, single: true }, 10_200)).toBeNull();
});

test('a hole whose end the coverage held does not reach is a hole to the end', () => {
  const open: Qualities = { main: [span(0, 10_000)], sub: [span(0, 60_000)], single: false };
  expect(holeEnd(open, 20_000)).toBe(Number.POSITIVE_INFINITY);
});

/** Main has a hole of 3 s from 10 000; sub has none. */
const threeSeconds: Qualities = {
  main: [span(0, 10_000), span(13_000, 60_000)],
  sub: [span(0, 60_000)],
  single: false,
};

test('only a hole of two seconds or more is worth the switch', () => {
  expect(worthFilling(stalled, 10_200)).toBe(false);
  expect(inBriefHole(stalled, 10_200)).toBe(true);
  expect(worthFilling(threeSeconds, 10_200)).toBe(true);
  expect(inBriefHole(threeSeconds, 10_200)).toBe(false);
  expect(worthFilling(threeSeconds, 9_000)).toBe(false);
});

test('a hole whose edge the coverage held does not show is worth the switch, and its end is Infinity', () => {
  const open: Qualities = { main: [span(0, 10_000)], sub: [span(0, 60_000)], single: false };
  expect(holeEnd(open, 10_500)).toBe(Number.POSITIVE_INFINITY);
  expect(worthFilling(open, 10_500)).toBe(true);
});

test('a hole of a minute or less is a stall, a longer one is a quality that was not kept', () => {
  expect(inStall(threeSeconds, 10_200)).toBe(true);
  expect(inStall(stalled, 10_200)).toBe(false);
  const tiered: Qualities = {
    main: [span(0, 10_000), span(10_000 + STALL_MAX_MS + 1, 3_600_000)],
    sub: [span(0, 3_600_000)],
    single: false,
  };
  expect(inStall(tiered, 20_000)).toBe(false);
  // No main footage before it in the coverage held: its length is not known, so it is no stall.
  const open: Qualities = { main: [span(30_000, 60_000)], sub: [span(0, 60_000)], single: false };
  expect(inStall(open, 10_000)).toBe(false);
});

test('holes narrower than a pixel are closed, wider ones kept', () => {
  expect(closeSmallHoles(stalled.main, 2_000)).toEqual([span(0, 60_000)]);
  expect(closeSmallHoles(stalled.main, 1_500)).toEqual(stalled.main);
});

test('the track draws no low quality hairline for a stall of main that is under a pixel', () => {
  // A day on 1000 px: a pixel is 86.4 s, a stall of 1.5 s is nothing on it.
  const day = 24 * 3_600_000;
  const view = { topMs: day, zoom: 7 };
  const wide: Qualities = {
    main: [span(0, 10 * 3_600_000), span(10 * 3_600_000 + 1_500, day)],
    sub: [span(0, day)],
    single: false,
  };
  const bars = trackBars(wide, view, 1000);
  expect(bars.filter((bar) => bar.shade === 'low')).toEqual([]);
  expect(bars.filter((bar) => bar.shade === 'full')).toHaveLength(1);
});
