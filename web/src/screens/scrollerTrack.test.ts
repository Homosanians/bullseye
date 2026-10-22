import { expect, test } from 'vitest';
import type { Coverage, Drop } from '../api/types';
import {
  describeTrackAt,
  highQualityAt,
  lostTicks,
  lowQualityAt,
  qualitiesOf,
  shadeSpans,
  trackBars,
} from './scrollerTrack';

const TOP = Date.parse('2026-10-22T12:00:00Z');
const MINUTE = 60_000;
/** One hour on 600 pixels: six seconds a pixel. */
const VIEW = { topMs: TOP, zoom: 3 };
const HEIGHT = 600;
const at = (minutesAgo: number) => new Date(TOP - minutesAgo * MINUTE).toISOString();
const range = (fromAgo: number, toAgo: number) => ({ start: at(fromAgo), end: at(toAgo) });

const coverage: Coverage = {
  streams: [
    { role: 'main', ranges: [range(40, 20)] },
    { role: 'sub', ranges: [range(55, 5)] },
  ],
  drops: [],
};
const both = ['main', 'sub'] as const;

test('the track is solid where both qualities are recorded and faint where only low quality is', () => {
  const { full, low } = shadeSpans(qualitiesOf(coverage, both));

  expect(full).toEqual([{ startMs: TOP - 40 * MINUTE, endMs: TOP - 20 * MINUTE }]);
  // Low quality alone is what the sub stream has outside the main stream's footage.
  expect(low).toEqual([
    { startMs: TOP - 55 * MINUTE, endMs: TOP - 40 * MINUTE },
    { startMs: TOP - 20 * MINUTE, endMs: TOP - 5 * MINUTE },
  ]);
});

test('nothing recorded draws nothing, and a camera with one stream is solid where that stream is', () => {
  expect(trackBars(qualitiesOf(null, both), VIEW, HEIGHT)).toEqual([]);

  const onlyMain: Coverage = {
    streams: [{ role: 'main', ranges: [range(30, 10)] }],
    drops: [],
  };
  const bars = trackBars(qualitiesOf(onlyMain, ['main']), VIEW, HEIGHT);
  expect(bars.map((bar) => bar.shade)).toEqual(['full']);
});

test('the bars sit where their time is on the scale, top first, and are cut at the view', () => {
  const bars = trackBars(qualitiesOf(coverage, both), VIEW, HEIGHT);

  expect(bars.map((bar) => bar.shade)).toEqual(['low', 'full', 'low']);
  // The newest bar starts 5 minutes (50 pixels) from the top and is 15 minutes (150 pixels) long.
  expect(bars[0]?.top).toBeCloseTo(50);
  expect(bars[0]?.height).toBeCloseTo(150);
  expect((bars[2]?.top ?? 0) + (bars[2]?.height ?? 0)).toBeLessThanOrEqual(HEIGHT);
  const zoomedIn = trackBars(
    qualitiesOf(coverage, both),
    { topMs: TOP - 30 * MINUTE, zoom: 1 },
    HEIGHT,
  );
  // 15 minutes on the view: only the stretch inside it is drawn.
  expect(zoomedIn.every((bar) => bar.top >= 0 && bar.top + bar.height <= HEIGHT + 1)).toBe(true);
});

const drop = (
  fromAgo: number,
  toAgo: number,
  cause: string,
  role: 'main' | 'sub' = 'main',
): Drop => ({
  role,
  cause,
  ...range(fromAgo, toAgo),
});

test('lost footage is a tick at the middle of the lost stretch, with the reason', () => {
  const ticks = lostTicks([drop(30, 29, 'writerBehind')], VIEW, HEIGHT);

  expect(ticks).toHaveLength(1);
  expect(ticks[0]?.top).toBeCloseTo((29.5 * MINUTE) / (3_600_000 / HEIGHT));
  expect(ticks[0]?.title).toBe('Footage lost: the disk was too slow');
});

test('the drops of both streams over the same stretch are one tick that tells every reason', () => {
  const ticks = lostTicks(
    [drop(30, 29, 'writerBehind', 'main'), drop(30, 29.5, 'storageFailure', 'sub')],
    VIEW,
    HEIGHT,
  );

  expect(ticks).toHaveLength(1);
  expect(ticks[0]?.title).toBe('Footage lost: the disk was too slow; writing to the disk failed');
});

test('drops off the view draw no tick, and a cause the build does not know is worded in general', () => {
  expect(lostTicks([drop(120, 119, 'writerBehind')], VIEW, HEIGHT)).toEqual([]);
  expect(lostTicks([drop(10, 9, 'somethingNew')], VIEW, HEIGHT)[0]?.title).toBe(
    'Footage lost: the recorder could not store it',
  );
});

test('the tooltip says what exists at the time: both qualities, low only, nothing, lost or not yet', () => {
  const q = qualitiesOf(coverage, both);
  const lost = [drop(30, 29, 'writerBehind')];
  const text = (minutesAgo: number, drops: Drop[] = []) =>
    describeTrackAt(q, drops, TOP - minutesAgo * MINUTE, TOP);

  expect(text(25)).toBe('Both qualities');
  expect(text(50)).toBe('Low quality only');
  expect(text(2)).toBe('Nothing recorded');
  expect(text(29.5, lost)).toBe('Footage lost: the disk was too slow');
  expect(describeTrackAt(q, [], TOP + MINUTE, TOP)).toBe('In the future');
  // High quality without low is said too, for a camera that has both streams.
  const mainOnly = qualitiesOf(
    { streams: [{ role: 'main', ranges: [range(30, 10)] }], drops: [] },
    both,
  );
  expect(describeTrackAt(mainOnly, [], TOP - 20 * MINUTE, TOP)).toBe('High quality only');
});

test('a pointer a pixel from a thin tick is on it', () => {
  const q = qualitiesOf(coverage, both);
  const lost = [drop(30, 30 - 1 / 60, 'writerBehind')];
  const moment = TOP - 30 * MINUTE + 25_000;

  expect(describeTrackAt(q, lost, moment, TOP)).toBe('Both qualities');
  expect(describeTrackAt(q, lost, moment, TOP, 30_000)).toBe('Footage lost: the disk was too slow');
});

test('a camera with one stream is recorded or not', () => {
  const q = qualitiesOf({ streams: [{ role: 'main', ranges: [range(30, 10)] }], drops: [] }, [
    'main',
  ]);

  expect(describeTrackAt(q, [], TOP - 20 * MINUTE, TOP)).toBe('Recorded');
  expect(describeTrackAt(q, [], TOP - 40 * MINUTE, TOP)).toBe('Nothing recorded');
});

test('high and low quality are offered where the coverage does not say', () => {
  const q = qualitiesOf(coverage, both);
  const asked = { fromMs: TOP - 60 * MINUTE, toMs: TOP };

  expect(highQualityAt(q, asked, TOP - 30 * MINUTE)).toBe(true);
  expect(highQualityAt(q, asked, TOP - 50 * MINUTE)).toBe(false);
  expect(lowQualityAt(q, asked, TOP - 50 * MINUTE)).toBe(true);
  // Outside what was asked, or before it arrived: not disabled on a guess.
  expect(highQualityAt(q, asked, TOP - 90 * MINUTE)).toBe(true);
  expect(highQualityAt(q, null, TOP - 50 * MINUTE)).toBe(true);
});
