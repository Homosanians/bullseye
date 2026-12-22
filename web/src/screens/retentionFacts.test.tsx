import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { SettingData, StorageHealth, StreamEstimate } from '../api/types';
import {
  calendarSpan,
  datedReach,
  laneNote,
  laneRange,
  laneSegments,
  laneTips,
} from './settings/retentionCalendar';
import { gridOf } from './settings/retentionGrid';
import {
  acrossCameras,
  cameraNumbers,
  formatKept,
  keptEstimates,
  type KeptNumbers,
} from './settings/retentionNumbers';
import { RetentionTimeline } from './settings/RetentionTimeline';

/*
 * A full disk, recording since 51 days back, events in a 25% share. Events outlive continuous footage and may still
 * grow at its cost, but that growth is in the future: the timeline draws only footage that is kept, and a camera's
 * rows say what is expected. (The page drew 39 days of "room left" over dates before the first recording.)
 */

const DAY = 86_400_000;
const at = Date.parse('2026-12-22T12:00:00Z');
const back = (days: number) => new Date(at - days * DAY).toISOString();
const GB = 1e9;

function stream(
  cameraId: string,
  role: 'main' | 'sub',
  figures: {
    used: number;
    perDay: number;
    events: number;
    continuous: number;
    event: number | null;
  },
): StreamEstimate {
  const { used, perDay, events, continuous, event } = figures;
  return {
    cameraId,
    stream: role,
    budgetBytes: used * GB,
    usedBytes: used * GB,
    bytesPerDay: perDay * GB,
    estimatedDays: null,
    oldest: back(Math.max(continuous, event ?? 0)),
    continuousOldest: back(continuous),
    settled: false,
    eventBytesPerDay: events * GB,
    eventOldest: event === null ? null : back(event),
  };
}

const STREAMS = [
  // Few events: its share holds 75 d, 51 are kept.
  stream('cam1', 'main', { used: 90, perDay: 30, events: 0.3, continuous: 2.5, event: 51 }),
  stream('cam1', 'sub', { used: 60, perDay: 6, events: 0.06, continuous: 9.5, event: 51 }),
  // No event in the last week, yet events of 12 d ago are kept.
  stream('cam2', 'main', { used: 48, perDay: 16, events: 0, continuous: 3, event: 12 }),
  stream('cam2', 'sub', { used: 60, perDay: 6, events: 0, continuous: 10, event: 12 }),
  // Never an event.
  stream('cam3', 'main', { used: 23, perDay: 7.6, events: 0, continuous: 3, event: null }),
  stream('cam3', 'sub', { used: 11, perDay: 1.1, events: 0, continuous: 10, event: null }),
];
const STORAGE: StorageHealth = {
  limitBytes: 292 * GB,
  usedBytes: 292 * GB,
  filesystemBytes: 292 * GB,
  reachDays: null,
  totalDays: 30,
  limitedByFreeSpace: true,
  strategy: 'space',
  streams: STREAMS,
  deletedCameras: [],
};
const STANDARD: Record<string, SettingData> = {
  'retention.event_mode': 'share',
  'retention.event_space_percent': 25,
  'retention.event_quality': 'split',
  'logs.event_days': 90,
};
const read = (path: string): SettingData | null => STANDARD[path] ?? null;
const GRID = gridOf(read, 'space');
const camera = (id: string) => {
  const numbers = cameraNumbers({ id, read, storage: STORAGE, streams: STREAMS, today: at });
  if (numbers === null) throw new Error(`no numbers for ${id}`);
  return numbers;
};
const cameras = ['cam1', 'cam2', 'cam3'].map(camera);

test("a camera's panel draws the footage it keeps and nothing past its oldest recording", () => {
  const numbers = camera('cam1');
  expect(calendarSpan(numbers)).toBeCloseTo(51, 6);
  expect(laneSegments(numbers.regularHigh, numbers.eventHigh)).toEqual([
    { kind: 'regular', near: 0, far: 2.5 },
    { kind: 'events', near: 2.5, far: 51 },
  ]);
  const { container } = render(<RetentionTimeline numbers={numbers} today={at} />);
  expect(container.textContent).not.toMatch(/room/i);
  expect(container.querySelector('[data-shade="fits"], [data-run$="fits"]')).toBeNull();
  expect(container.querySelector('[role="img"]')?.getAttribute('aria-label')).not.toMatch(/fits/);
});

test('the Retention page draws the footage kept now, its axis ending at the oldest of any camera', () => {
  const numbers = acrossCameras(GRID, cameras);
  const ranges = { high: laneRange(cameras, 'high'), low: laneRange(cameras, 'low') };
  expect(calendarSpan(numbers, ranges)).toBeCloseTo(51, 6);
  expect(ranges.high?.min).toBeCloseTo(2.5, 6);
  expect(ranges.high?.max).toBeCloseTo(3, 6);
  const tips = laneTips(
    'high',
    ['regularHigh', 'eventHigh'],
    numbers.regularHigh,
    numbers.eventHigh,
    ranges.high,
    at,
  );
  expect(Object.values(tips).some((tip) => /room/i.test(tip.line))).toBe(false);
});

test("a camera's rows say what is kept now and what is expected, only where the two differ", () => {
  const rows = keptEstimates(GRID, camera('cam1'));
  expect(rows.eventHigh.detail).toBe('51 d, 75 d expected');
  // The event log keeps an event 90 days: no more is expected.
  expect(rows.eventLow.detail).toBe('51 d, 90 d expected');
  // Continuous footage gives up a little to the growing events: shown alike, said once.
  expect(formatKept({ now: 3.1, fits: 2.9, cap: null })).toBe('3 d');
  expect(formatKept({ now: 51, fits: 30, cap: null })).toBe('51 d, 30 d expected');
});

test('a week without events never shows less than the event footage that is kept', () => {
  const rows = keptEstimates(GRID, camera('cam2'));
  expect(rows.eventHigh.detail).toBe('12 d');
  expect(rows.eventLow.detail).toBe('12 d');
});

test('the Retention page rows say the range kept now, never one camera beside all of them', () => {
  const rows = keptEstimates(GRID, acrossCameras(GRID, cameras));
  expect(rows.regularHigh.detail).toBe('3 d');
  expect(rows.eventHigh.detail).toBe('12 to 51 d');
  expect(rows.eventLow.detail).toBe('12 to 51 d');
});

test('while a change is not saved, the Retention page rows add the range it is expected to give', () => {
  const rows = keptEstimates(GRID, acrossCameras(GRID, cameras, { preview: true }));
  expect(rows.eventHigh.detail).toBe('12 to 51 d, 12 to 75 d expected');
});

test('continuous footage is drawn to where it really ends, also while older events are kept', () => {
  // Far from its limit (30 d fit), its oldest footage an event: the recorder says the continuous footage's own age.
  const young = STREAMS.map((each) =>
    each.cameraId === 'cam1' ? { ...each, budgetBytes: each.budgetBytes * 10 } : each,
  );
  const numbers = cameraNumbers({
    id: 'cam1',
    read,
    storage: { ...STORAGE, streams: young },
    streams: young,
    today: at,
  });
  expect(numbers?.regularHigh.now).toBeCloseTo(2.5, 6);
});

const said = (over: Partial<KeptNumbers>): KeptNumbers => ({
  now: null,
  fits: null,
  cap: null,
  ...over,
});

test('an event row with no events kept and none in the last week forecasts nothing: its note says why', () => {
  const none = said({ fits: 3, noGain: 'noEvents' });
  expect(formatKept(none)).toBe('no events in the last week');
  expect(datedReach(none, 0)).toBe('no events in the last week');
  // What it still keeps is said, and nothing of the continuous footage's days.
  expect(formatKept(said({ now: 5, fits: 3, noGain: 'noEvents' }))).toBe('5 d');
});

test('the text alternative says the range the row says while a change is not saved', () => {
  const across = said({
    now: 51,
    nowShortest: 12,
    fits: 75,
    shortest: 12,
    across: true,
    preview: true,
  });
  expect(formatKept(across)).toBe('12 to 51 d, 12 to 75 d expected');
  expect(datedReach(across, Date.parse('2026-12-22T12:00:00Z'))).toMatch(/, 12 to 75 d expected$/);
});

test('a capped lane with no footage known does not claim the cap as footage', () => {
  const lane = laneNote(said({ fits: 4, cap: 0.5 }), said({}), 0);
  expect(lane).not.toMatch(/12 h/);
});
