import { expect, test } from 'vitest';
import {
  ZOOM_SPANS_MS,
  labelStepMinutes,
  minorStepMs,
  minorTicks,
  scaleLabels,
  type ScaleView,
} from './timeScale';
import { ZoneClock } from './zoneClock';

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const NOW = Date.parse('2026-10-13T15:00:00Z');
const utc = new ZoneClock('UTC');

test('minor ticks follow the labels: 1 minute between 10-minute labels, 5 between 30, 15 between 60', () => {
  expect(minorStepMs(10)).toBe(MINUTE);
  expect(minorStepMs(30)).toBe(5 * MINUTE);
  expect(minorStepMs(60)).toBe(15 * MINUTE);
  // Whatever the label step, the minor step divides it, so the ticks fall evenly between labels.
  for (const step of [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440]) {
    expect((step * MINUTE) % minorStepMs(step)).toBe(0);
    expect(minorStepMs(step)).toBeLessThan(step * MINUTE);
  }
});

test.each([
  // zoom, label step in minutes, minor step in minutes
  [0, 1, 1 / 6],
  [1, 1, 1 / 6],
  [2, 2, 0.5],
  [3, 5, 1],
  [4, 15, 5],
  [5, 30, 5],
  [6, 60, 15],
  [7, 120, 30],
])('zoom %i: labels every %f min, minor ticks every %f min', (zoom, labelMin, minorMin) => {
  // Seven past, so that the view begins between two ticks at every zoom.
  const view: ScaleView = { topMs: Date.parse('2026-10-13T15:07:00Z'), zoom };
  expect(labelStepMinutes(view, 600)).toBe(labelMin);
  expect(minorStepMs(labelMin)).toBe(minorMin * MINUTE);
  const ticks = minorTicks(utc, view, 600);
  const span = ZOOM_SPANS_MS[zoom] ?? 0;
  // As many ticks as steps fit, less the ones that are labels.
  const labels = scaleLabels(utc, view, 600);
  const steps = Math.floor(span / (minorMin * MINUTE));
  expect(ticks.length).toBeGreaterThan(steps - labels.length - 2);
  expect(ticks.length).toBeLessThanOrEqual(steps + 1);
  expect(ticks.length).toBeGreaterThan(labels.length);
  const labelled = new Set(labels.map((label) => label.timeMs));
  for (const [index, tick] of ticks.entries()) {
    expect(tick.y).toBeGreaterThanOrEqual(0);
    expect(tick.y).toBeLessThanOrEqual(600);
    // Not on a label's moment, but on the minor grid, newest first.
    expect(labelled.has(tick.timeMs)).toBe(false);
    expect(tick.timeMs % Math.round(minorMin * MINUTE)).toBe(0);
    if (index > 0) expect(ticks[index - 1]?.timeMs).toBeGreaterThan(tick.timeMs);
  }
});

test('an hour of labels every 5 minutes has a minute tick between each pair', () => {
  const view: ScaleView = { topMs: Date.parse('2026-10-13T15:07:00Z'), zoom: 3 };
  const ticks = minorTicks(utc, view, 600).map((tick) => new Date(tick.timeMs).getUTCMinutes());
  // From 15:07 down, every minute is there but the fifths.
  expect(ticks.slice(0, 5)).toEqual([7, 6, 4, 3, 2]);
  expect(ticks.every((minute) => minute % 5 !== 0)).toBe(true);
  expect(ticks).toHaveLength(49);
});

test('minor ticks fall on the wall clock of a zone that is half an hour off UTC', () => {
  const kolkata = new ZoneClock('Asia/Kolkata');
  const view: ScaleView = { topMs: Date.parse('2026-10-13T15:07:00Z'), zoom: 6 };
  const ticks = minorTicks(kolkata, view, 600);
  expect(ticks.length).toBeGreaterThan(0);
  for (const tick of ticks) expect((tick.timeMs + 5.5 * HOUR) % (15 * MINUTE)).toBe(0);
});

test('a long scale draws only the ticks in view: a day, however tall, stays about a hundred', () => {
  const view: ScaleView = { topMs: NOW, zoom: ZOOM_SPANS_MS.length - 1 };
  for (const height of [200, 600, 1200]) {
    expect(minorTicks(utc, view, height).length).toBeLessThanOrEqual(100);
  }
  // Too tight to tell apart: none rather than a blur.
  expect(minorTicks(utc, view, 5)).toEqual([]);
});

/** The wall clock of a zone at a moment, as minutes of the day and the date. */
function wall(zone: string, timeMs: number) {
  const parts = new Intl.DateTimeFormat('en-US', {
    timeZone: zone,
    hourCycle: 'h23',
    hour: '2-digit',
    minute: '2-digit',
    day: '2-digit',
  }).formatToParts(timeMs);
  const get = (type: string) => Number(parts.find((part) => part.type === type)?.value);
  return { minutes: get('hour') * 60 + get('minute'), day: get('day') };
}

test.each([
  ['the day the clocks go back', 'America/New_York', '2026-11-01T09:30:00Z'],
  ['the day the clocks go forward', 'America/New_York', '2026-03-08T09:30:00Z'],
  ['a zone whose clocks change by half an hour', 'Australia/Lord_Howe', '2026-10-03T22:10:00Z'],
  [
    'the day the clocks go back, in a half hour zone',
    'Australia/Lord_Howe',
    '2026-04-04T22:10:00Z',
  ],
])('minor ticks across %s stay on the wall clock, once each', (_name, zone, top) => {
  const clock = new ZoneClock(zone);
  const view: ScaleView = { topMs: Date.parse(top), zoom: ZOOM_SPANS_MS.length - 1 };
  const ticks = minorTicks(clock, view, 600);
  expect(ticks.length).toBeGreaterThanOrEqual(30);
  expect(ticks.length).toBeLessThanOrEqual(48);
  const times = ticks.map((tick) => tick.timeMs);
  expect(new Set(times).size).toBe(times.length);
  for (const timeMs of times) expect(wall(zone, timeMs).minutes % 30).toBe(0);
  // Newest first, the gaps one step or, across a label, two: the change of clocks loses none
  // and doubles none (the same wall time an hour apart is two ticks).
  const gaps = times.slice(1).map((timeMs, index) => (times[index] ?? 0) - timeMs);
  for (const gap of gaps) {
    expect(gap % (30 * MINUTE)).toBe(0);
    expect(gap).toBeLessThanOrEqual(2 * 60 * MINUTE);
  }
  // The step itself is half an hour: most gaps are one step.
  expect(Math.min(...gaps)).toBe(30 * MINUTE);
});

test.each([
  ['Europe/Moscow', '2026-10-13T00:20:00Z', 4],
  ['America/New_York', '2026-11-01T06:20:00Z', 3],
  ['Asia/Kolkata', '2026-10-13T19:00:00Z', 5],
  ['Australia/Lord_Howe', '2026-10-03T16:20:00Z', 6],
  ['America/Sao_Paulo', '2026-10-13T03:20:00Z', 2],
])('in %s a label that a day label crowded out keeps its minor tick', (zone, top, zoom) => {
  const clock = new ZoneClock(zone);
  const view: ScaleView = { topMs: Date.parse(top), zoom };
  const ticks = new Set(minorTicks(clock, view, 600).map((tick) => tick.timeMs));
  const labelled = new Set(scaleLabels(clock, view, 600).map((label) => label.timeMs));
  const step = minorStepMs(labelStepMinutes(view, 600));
  const bottom = view.topMs - (ZOOM_SPANS_MS[zoom] ?? 0);
  // Every moment of the minor grid is a tick or a label: none is lost in between.
  for (const timeMs of clock.ticks(bottom, view.topMs, step / MINUTE)) {
    expect(ticks.has(timeMs) || labelled.has(timeMs)).toBe(true);
  }
});
