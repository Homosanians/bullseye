import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { SettingData, StorageHealth, StreamEstimate } from '../api/types';
import { gridOf } from './settings/retentionGrid';
import { laneNote, laneRange, laneTips } from './settings/retentionCalendar';
import { formatDateWords } from '../time/boxTime';
import {
  acrossCameras,
  cameraNumbers,
  keptEstimates,
  limitOf,
  type CellNumbers,
} from './settings/retentionNumbers';
import { RetentionTimeline } from './settings/RetentionTimeline';

/*
 * The owner's case (Retention, Keep footage By space, preset Standard, no age limit): nine cameras recording since
 * Nov 1 on a full disk, events kept in a 25% share. A camera that records almost no events would take years to fill
 * its share, but under Automatic with no age limit a share's event footage lives only as long as the event log keeps
 * its event (`logs.event_days`, 90 d by default: EventFootage.Protection, EventLogPurge). Past that the footage is
 * continuous footage again and goes with it. The rows and the lane's "Fits" must stop at the event log's days.
 */

const DAY = 86_400_000;
const at = Date.parse('2026-12-08T12:00:00Z');
const back = (days: number) => new Date(at - days * DAY).toISOString();

/** A stream on a full disk: it holds all of its budget. */
function stream(
  cameraId: string,
  role: 'main' | 'sub',
  budget: number,
  perDay: number,
  events: number,
  oldest: number,
  eventOldest: number | null,
): StreamEstimate {
  return {
    cameraId,
    stream: role,
    budgetBytes: budget,
    usedBytes: budget,
    bytesPerDay: perDay,
    estimatedDays: null,
    oldest: back(oldest),
    settled: false,
    eventBytesPerDay: events,
    eventOldest: eventOldest === null ? null : back(eventOldest),
  };
}

/*
 * Camera 1 records almost no events: its share holds 180 d of high and 667 d of low quality events at its rate.
 * Camera 2 records none at all. Camera 3 records many: 12 h of high quality continuous footage, 3 d of its events.
 * Camera 4 keeps 3 d of low quality continuous footage and 11 d of its events. The others sit in between.
 */
const STREAMS: StreamEstimate[] = [
  stream('cam1', 'main', 2000, 1000, 500 / 180, 37, 37),
  stream('cam1', 'sub', 1000, 100, 250 / 667, 37, 37),
  stream('cam2', 'main', 3000, 1000, 0, 3, null),
  stream('cam2', 'sub', 1100, 100, 0, 11, null),
  stream('cam3', 'main', 1200, 1900, 100, 3, 3),
  stream('cam3', 'sub', 800, 100, 5, 37, 37),
  stream('cam4', 'main', 2000, 1000, 20, 25, 25),
  stream('cam4', 'sub', 440, 120, 10, 11, 11),
  ...['cam5', 'cam6', 'cam7', 'cam8', 'cam9'].flatMap((id) => [
    stream(id, 'main', 2000, 1000, 20, 25, 25),
    stream(id, 'sub', 800, 100, 5, 30, 30),
  ]),
];

const STORAGE: StorageHealth = {
  limitBytes: 25_000,
  usedBytes: 25_000,
  filesystemBytes: 25_000,
  reachDays: null,
  totalDays: 30,
  limitedByFreeSpace: true,
  strategy: 'space',
  streams: STREAMS,
  deletedCameras: [],
};

/** Standard: all four rows Max allocated, events in a 25% share split as the camera's space, no age limit. */
const STANDARD: Record<string, SettingData> = {
  'retention.event_mode': 'share',
  'retention.event_space_percent': 25,
  'retention.event_quality': 'split',
  'logs.event_days': 90,
};
const readOf =
  (extra: Record<string, SettingData> = {}) =>
  (path: string): SettingData | null =>
    extra[path] ?? STANDARD[path] ?? null;

const IDS = STREAMS.map((each) => each.cameraId).filter((id, i, all) => all.indexOf(id) === i);

function camerasOf(extra: Record<string, SettingData> = {}): CellNumbers[] {
  const read = readOf(extra);
  return IDS.map((id) => {
    const numbers = cameraNumbers({ id, read, storage: STORAGE, streams: STREAMS, today: at });
    if (numbers === null) throw new Error(`no numbers for ${id}`);
    return numbers;
  });
}

function globalRows(extra: Record<string, SettingData> = {}) {
  const grid = gridOf(readOf(extra), 'space');
  const cameras = camerasOf(extra);
  const numbers = acrossCameras(grid, cameras);
  return { numbers, rows: keptEstimates(grid, numbers), cameras };
}

test('nine cameras on a full disk: the event rows stop at the event log days, the continuous rows as they were', () => {
  const { rows } = globalRows();
  expect(IDS).toHaveLength(9);
  expect(rows.regularHigh.detail).toBe('12 h to 3 d');
  expect(rows.regularLow.detail).toBe('3 to 11 d');
  // Was "37 of 3 to 180 d" and "37 of 11 to 667 d": the quiet camera's share, years at its event rate.
  expect(rows.eventHigh.detail).toBe('37 of 3 to 90 d');
  expect(rows.eventLow.detail).toBe('37 of 11 to 90 d');
});

test("the low quality lane's faint run offers the room up to the event log days, not 630 d", () => {
  const { numbers, cameras } = globalRows();
  const tips = laneTips(
    'low',
    ['regularLow', 'eventLow'],
    numbers.regularLow,
    numbers.eventLow,
    laneRange(cameras, 'low'),
    at,
  );
  expect(tips['low:run:events-fits']).toEqual({
    heading: 'Events, low quality',
    line: 'Fits 53 d more',
  });
});

test('the quiet camera keeps its events 90 d, and its continuous footage the room they no longer take', () => {
  const quiet = camerasOf()[0];
  if (quiet === undefined) throw new Error('no camera');
  expect(limitOf(quiet.eventLow)).toBeCloseTo(90, 6);
  expect(limitOf(quiet.eventHigh)).toBeCloseTo(90, 6);
  // 90 d of events at its rate, the rest of its budget for continuous footage.
  expect(limitOf(quiet.regularLow)).toBeCloseTo((1000 - (250 / 667) * 90) / (100 - 250 / 667), 6);
  expect(limitOf(quiet.regularHigh)).toBeCloseTo((2000 - (500 / 180) * 90) / (1000 - 500 / 180), 6);
});

test('the event log days as set, not the built-in 90', () => {
  const { rows } = globalRows({ 'logs.event_days': 30 });
  // Events at most 30 d, and the 37 d old ones are past that: the row is at its limit.
  expect(rows.eventLow.detail).toBe('11 to 30 d');
  expect(rows.eventHigh.detail).toBe('3 to 30 d');
});

test('with an age limit the event log days do not bound the share: the age limit does', () => {
  const { rows } = globalRows({ 'retention.max_days': 365 });
  expect(rows.eventLow.detail).toBe('37 of 11 to 365 d');
  expect(rows.eventHigh.detail).toBe('37 of 3 to 180 d');
});

/*
 * The owner's storage bar reads Free 0 B, and the timeline's faint part said "Faint: room left" (2026-12-10). Nothing is
 * free: the faint part is what a camera's share fits but its footage has not reached yet. A camera recording since
 * Dec 7 on this full disk fits 11 d of low quality footage and keeps 1 d: its other 10 d are held now by footage over
 * other cameras' shares, which goes first as its own grows. The words say what fits, never room that is left.
 */
const NEW_CAMERA: StreamEstimate[] = [
  ...STREAMS.filter((each) => each.cameraId !== 'cam4'),
  stream('cam4', 'main', 2000, 1000, 20, 1, 0.5),
  stream('cam4', 'sub', 440, 40, 0, 1, null),
];

test('on a full disk the faint run says what more fits, never room left', () => {
  const storage = { ...STORAGE, streams: NEW_CAMERA };
  expect(storage.limitBytes - storage.usedBytes).toBe(0);
  const camera = cameraNumbers({
    id: 'cam4',
    read: readOf(),
    storage,
    streams: NEW_CAMERA,
    today: at,
  });
  if (camera === null) throw new Error('no numbers');
  expect(camera.regularLow.now).toBeCloseTo(1, 6);
  expect(camera.regularLow.fits).toBeCloseTo(11, 0);
  const tips = laneTips(
    'low',
    ['regularLow', 'eventLow'],
    camera.regularLow,
    camera.eventLow,
    null,
    at,
  );
  expect(tips['low:run:regular-fits']).toEqual({
    heading: 'Continuous, low quality',
    // Its low quality records no events yet: the continuous run says why no events run follows it.
    line: 'Fits 10 d more. No event rate measured yet',
  });
  expect(Object.values(tips).some((tip) => /room/i.test(tip.line))).toBe(false);
});

test('the legend calls the faint part what fits and is not kept yet', () => {
  const camera = cameraNumbers({
    id: 'cam4',
    read: readOf(),
    storage: { ...STORAGE, streams: NEW_CAMERA },
    streams: NEW_CAMERA,
    today: at,
  });
  if (camera === null) throw new Error('no numbers');
  const { container } = render(<RetentionTimeline numbers={camera} today={at} />);
  const keys = [...container.querySelectorAll('[data-legend] [data-key]')].map(
    (key) => key.textContent,
  );
  expect(keys).toContain('Faint: fits, not kept yet');
  expect(keys.join(' ')).not.toMatch(/room/i);
});

/*
 * The owner's camera added on Dec 8 read "since 9 Dec" on both lanes (2026-12-10). A lane's date is the day its oldest
 * footage began, in the server's zone: never its age rounded to whole days and stepped back from today, which names
 * the next day for footage from late evening read in the morning (1.42 d rounds to 1).
 */
test('a camera added late on Dec 8 reads since Dec 8 in the morning of Dec 10, the day its footage began', () => {
  const morning = Date.parse('2026-12-10T08:00:00Z');
  const added = '2026-12-08T22:00:00Z';
  const streams: StreamEstimate[] = [
    { ...stream('cam4', 'main', 2000, 1000, 0, 0, null), oldest: added },
    { ...stream('cam4', 'sub', 440, 40, 0, 0, null), oldest: added },
  ];
  const camera = cameraNumbers({
    id: 'cam4',
    read: readOf(),
    storage: { ...STORAGE, streams },
    streams,
    today: morning,
  });
  if (camera === null) throw new Error('no numbers');
  const dec8 = formatDateWords(Date.parse('2026-12-08T12:00:00Z'), { year: false });
  expect(laneNote(camera.regularLow, camera.eventLow, morning)).toBe(`since ${dec8}`);
  const tips = laneTips(
    'low',
    ['regularLow', 'eventLow'],
    camera.regularLow,
    camera.eventLow,
    null,
    morning,
  );
  expect(tips['low:run:regular-now']?.line).toMatch(new RegExp(`since ${dec8}`));
});
