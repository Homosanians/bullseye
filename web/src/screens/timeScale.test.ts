import { expect, test } from 'vitest';
import {
  DEFAULT_ZOOM,
  ZOOM_EASE_MS,
  ZOOM_SPANS_MS,
  clampLevel,
  clampTop,
  easeLevel,
  keyStepMs,
  labelStepMinutes,
  positionOf,
  scaleLabels,
  showMoment,
  spanAt,
  spanOf,
  timeAt,
  zoomBy,
  zoomEaseMs,
  type ScaleView,
} from './timeScale';
import { ZoneClock } from './zoneClock';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const NOW = Date.parse('2026-10-13T15:00:00Z');
const utc = new ZoneClock('UTC');
const york = new ZoneClock('America/New_York');

test('zoom levels run from five minutes to a day, finest first, and the view opens at an hour', () => {
  expect(ZOOM_SPANS_MS[0]).toBe(5 * MINUTE);
  expect(ZOOM_SPANS_MS.at(-1)).toBe(24 * HOUR);
  expect([...ZOOM_SPANS_MS]).toEqual([...ZOOM_SPANS_MS].sort((a, b) => a - b));
  expect(spanOf({ topMs: NOW, zoom: DEFAULT_ZOOM })).toBe(HOUR);
  // Past either end, the nearest level.
  expect(spanOf({ topMs: NOW, zoom: -3 })).toBe(5 * MINUTE);
  expect(spanOf({ topMs: NOW, zoom: 99 })).toBe(24 * HOUR);
});

test('a moment to a position and back is the same moment, the newest at the top', () => {
  const view: ScaleView = { topMs: NOW, zoom: DEFAULT_ZOOM };
  expect(positionOf(NOW, view, 600)).toBe(0);
  expect(positionOf(NOW - HOUR, view, 600)).toBe(600);
  expect(positionOf(NOW - 15 * MINUTE, view, 600)).toBe(150);
  for (const y of [0, 1, 37.5, 299, 600]) {
    expect(positionOf(timeAt(y, view, 600), view, 600)).toBeCloseTo(y, 6);
  }
  expect(timeAt(300, view, 600)).toBe(NOW - 30 * MINUTE);
});

test('labels are as fine as leaves forty pixels between them', () => {
  const hour: ScaleView = { topMs: NOW, zoom: DEFAULT_ZOOM };
  // An hour on 600 px is 10 px a minute: every 5 minutes.
  expect(labelStepMinutes(hour, 600)).toBe(5);
  // The same hour on 200 px: every 15 minutes.
  expect(labelStepMinutes(hour, 200)).toBe(15);
  const day: ScaleView = { topMs: NOW, zoom: ZOOM_SPANS_MS.length - 1 };
  expect(labelStepMinutes(day, 600)).toBe(120);

  const labels = scaleLabels(utc, hour, 600);
  expect(labels.map((label) => label.text)).toEqual([
    '3 PM',
    '2:55 PM',
    '2:50 PM',
    '2:45 PM',
    '2:40 PM',
    '2:35 PM',
    '2:30 PM',
    '2:25 PM',
    '2:20 PM',
    '2:15 PM',
    '2:10 PM',
    '2:05 PM',
    '2 PM',
  ]);
  const gaps = labels.slice(1).map((label, index) => label.y - (labels[index]?.y ?? 0));
  expect(gaps.every((gap) => gap === 50)).toBe(true);
  expect(keyStepMs(hour, 600)).toBe(5 * MINUTE);
});

test('the first moment of a day is labelled with its date, at any zoom', () => {
  const midnight = Date.parse('2026-10-13T00:00:00Z');
  const fine: ScaleView = { topMs: midnight + 10 * MINUTE, zoom: 1 };
  const labels = scaleLabels(utc, fine, 600);
  const day = labels.find((label) => label.timeMs === midnight);
  expect(day).toMatchObject({ text: 'Oct 13', day: true });
  expect(labels.filter((label) => label.day)).toHaveLength(1);
  // In New York the same instant is 8 PM; its day begins four hours later.
  expect(scaleLabels(york, fine, 600).some((label) => label.day)).toBe(false);
});

test('the day the clocks go back has 1 AM twice, an hour apart on the scale', () => {
  // 2026-11-01 in New York: 1 AM EDT is 05:00 UTC, 1 AM EST is 06:00 UTC.
  const view: ScaleView = { topMs: Date.parse('2026-11-01T08:30:00Z'), zoom: 5 };
  // Six hours on 300 px: a label every hour.
  const labels = scaleLabels(york, view, 300);
  const ones = labels.filter((label) => label.text === '1 AM');
  expect(ones.map((label) => new Date(label.timeMs).toISOString())).toEqual([
    '2026-11-01T06:00:00.000Z',
    '2026-11-01T05:00:00.000Z',
  ]);
  expect((ones[1]?.y ?? 0) - (ones[0]?.y ?? 0)).toBe(50);
  expect(labels.map((label) => label.text)).toEqual([
    '3 AM',
    '2 AM',
    '1 AM',
    '1 AM',
    'Nov 1',
    '11 PM',
  ]);
});

test('the day the clocks go forward has no 2 AM, and its hours stay an hour apart', () => {
  // 2026-03-08 in New York: 1 AM EST is 06:00 UTC, the next hour is 3 AM EDT at 07:00 UTC.
  const view: ScaleView = { topMs: Date.parse('2026-03-08T09:30:00Z'), zoom: 5 };
  const labels = scaleLabels(york, view, 300);
  expect(labels.map((label) => label.text)).toEqual([
    '5 AM',
    '4 AM',
    '3 AM',
    '1 AM',
    'Mar 8',
    '11 PM',
  ]);
  const ys = labels.map((label) => label.y);
  expect(ys.slice(1).map((y, index) => y - (ys[index] ?? 0))).toEqual([50, 50, 50, 50, 50]);
});

test('zooming keeps the playhead where it is on the scale, and the top never passes now', () => {
  const view: ScaleView = { topMs: NOW - HOUR, zoom: DEFAULT_ZOOM };
  const anchor = NOW - 90 * MINUTE;
  const finer = zoomBy(view, -1, anchor, NOW);
  expect(spanOf(finer)).toBe(30 * MINUTE);
  expect(positionOf(anchor, finer, 600)).toBeCloseTo(positionOf(anchor, view, 600), 6);

  const coarser = zoomBy(view, 1, anchor, NOW);
  expect(spanOf(coarser)).toBe(3 * HOUR);
  // Kept in place it would put the top in the future: the top is now instead.
  expect(coarser.topMs).toBe(NOW);

  const finest = { topMs: NOW, zoom: 0 };
  expect(zoomBy(finest, -1, NOW, NOW)).toBe(finest);
  expect(clampTop(NOW + 1, NOW)).toBe(NOW);
});

test('a moment off the view moves the view to it, and one on it moves nothing', () => {
  const view: ScaleView = { topMs: NOW, zoom: DEFAULT_ZOOM };
  expect(showMoment(view, NOW - 30 * MINUTE, NOW)).toBe(view);
  const earlier = showMoment(view, NOW - 2 * HOUR, NOW);
  expect(positionOf(NOW - 2 * HOUR, earlier, 600)).toBeCloseTo(540, 6);
  expect(showMoment(earlier, NOW - MINUTE, NOW).topMs).toBe(NOW);
});

test('a day that begins at 1 AM, between two label times, still gets its date label', () => {
  // Santiago, 2026-09-06: the clocks go from midnight to 1 AM, so the day begins at 1 AM
  // (04:00 UTC), and a day on 600 px has a label every two hours, on the even hours.
  const santiago = new ZoneClock('America/Santiago');
  const view: ScaleView = { topMs: Date.parse('2026-09-06T18:00:00Z'), zoom: 7 };
  const labels = scaleLabels(santiago, view, 600);
  const days = labels.filter((label) => label.day);
  expect(days.map((label) => [new Date(label.timeMs).toISOString(), label.text])).toEqual([
    ['2026-09-06T04:00:00.000Z', 'Sep 6'],
  ]);
  // No time label crowds it.
  const day = days[0]?.y ?? NaN;
  expect(labels.filter((label) => !label.day && Math.abs(label.y - day) < 40)).toEqual([]);
  // Top first, as everywhere.
  expect(labels.map((label) => label.timeMs)).toEqual(
    [...labels.map((label) => label.timeMs)].sort((a, b) => b - a),
  );
});

test('A zoom between two levels shows a span between theirs, in log space', () => {
  expect(spanAt(3)).toBe(HOUR);
  expect(spanAt(4)).toBe(3 * HOUR);
  // Halfway from an hour to three hours by ratio: an hour times the square root of three.
  expect(spanAt(3.5)).toBeCloseTo(HOUR * Math.sqrt(3), 3);
  expect(spanAt(3.25)).toBeGreaterThan(HOUR);
  expect(spanAt(3.25)).toBeLessThan(spanAt(3.5));
  expect(spanOf({ topMs: NOW, zoom: 3.5 })).toBe(spanAt(3.5));
});

test('A zoom past either end of the list is held at the end', () => {
  expect(clampLevel(-0.5)).toBe(0);
  expect(clampLevel(ZOOM_SPANS_MS.length + 2)).toBe(ZOOM_SPANS_MS.length - 1);
  expect(clampLevel(2.4)).toBe(2.4);
  expect(clampLevel(Number.NaN)).toBe(DEFAULT_ZOOM);
  expect(spanAt(-3)).toBe(ZOOM_SPANS_MS[0]);
  expect(spanAt(99)).toBe(ZOOM_SPANS_MS[ZOOM_SPANS_MS.length - 1]);
});

test('The zoom eases out toward its target and is there when the time is up', () => {
  expect(easeLevel(3, 2, 0, ZOOM_EASE_MS)).toBe(3);
  const early = easeLevel(3, 2, ZOOM_EASE_MS / 4, ZOOM_EASE_MS);
  const middle = easeLevel(3, 2, ZOOM_EASE_MS / 2, ZOOM_EASE_MS);
  // Ease-out: more than half the way in the first half of the time.
  expect(3 - middle).toBeGreaterThan(0.5);
  expect(middle).toBeLessThan(early);
  expect(easeLevel(3, 2, ZOOM_EASE_MS, ZOOM_EASE_MS)).toBe(2);
  expect(easeLevel(3, 2, ZOOM_EASE_MS * 5, ZOOM_EASE_MS)).toBe(2);
});

test('Reduced motion changes the zoom at once', () => {
  expect(zoomEaseMs(false)).toBe(ZOOM_EASE_MS);
  expect(ZOOM_EASE_MS).toBeGreaterThanOrEqual(150);
  expect(ZOOM_EASE_MS).toBeLessThanOrEqual(200);
  expect(zoomEaseMs(true)).toBe(0);
  expect(easeLevel(3, 1.5, 0, zoomEaseMs(true))).toBe(1.5);
});
