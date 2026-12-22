import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { SettingData, StorageHealth, StreamEstimate } from '../api/types';
import { eventCost } from './settings/eventCost';
import { gridOf } from './settings/retentionGrid';
import { laneTips } from './settings/retentionCalendar';
import {
  acrossCameras,
  cameraNumbers,
  cellNumbers,
  choiceFromRead,
  contextFromRead,
  footageAges,
  formatKept,
  keptEstimates,
  limitOf,
  type CellNumbers,
} from './settings/retentionNumbers';
import { RetentionGrid } from './settings/RetentionGridView';

/*
 * The server keeps each camera's event share and HQ share on its own (EventFootageRules, RetentionPlanner): the global
 * Retention page must say what the cameras keep, each worked out on its own, never the cameras pooled into one. And a
 * Max allocated event row whose share gains no days over continuous footage says why, in one muted line.
 */

const DAY = 86_400_000;
const at = Date.parse('2026-12-07T12:00:00Z');
const back = (days: number) => new Date(at - days * DAY).toISOString();

/** One high-quality stream: 10 a day into a budget of 100, `events` a day of it event footage. */
function main(cameraId: string, events: number, oldest: number, eventOldest: number | null) {
  return {
    cameraId,
    stream: 'main',
    budgetBytes: 100,
    usedBytes: 100,
    bytesPerDay: 10,
    estimatedDays: null,
    oldest: back(oldest),
    settled: false,
    eventBytesPerDay: events,
    eventOldest: eventOldest === null ? null : back(eventOldest),
  } satisfies StreamEstimate;
}

/** Events kept by their share, 25% of each camera's space. */
const SETTINGS: Record<string, SettingData> = {
  'retention.event_mode': 'share',
  'retention.event_space_percent': 25,
  'retention.event_quality': 'split',
};
const read = (path: string): SettingData | null => SETTINGS[path] ?? null;
const GRID = gridOf(read, 'space');

/**
 * Gate records few events: its 25 d of share outlast its continuous footage. Yard records many: its share holds 5 d,
 * less than its 10 d of continuous footage, so its events gain nothing.
 */
function storageOf(streams: StreamEstimate[]): StorageHealth {
  return {
    limitBytes: 1000,
    usedBytes: 0,
    filesystemBytes: 2000,
    reachDays: null,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'space',
    streams,
    deletedCameras: [],
  };
}
const STORAGE = storageOf([main('gate', 1, 3, 4), main('yard', 5, 5, null)]);

const numbersOf = (id: string, storage = STORAGE): CellNumbers => {
  const numbers = cameraNumbers({ id, read, storage, streams: storage.streams, today: at });
  if (numbers === null) throw new Error(`no numbers for ${id}`);
  return numbers;
};

/** What the page showed before: every camera's streams pooled into one projection. */
function pooled(storage = STORAGE): CellNumbers {
  return cellNumbers(
    GRID,
    eventCost(storage.streams, choiceFromRead(read), contextFromRead(read, 'space', 1000)),
    footageAges(storage.streams, at),
    null,
  );
}

test("the global rows are the cameras' range, shortest to longest, never a pooled number", () => {
  const gate = numbersOf('gate');
  const yard = numbersOf('yard');
  // Each camera on its own: gate keeps 8 d of continuous footage and 25 d of events, yard 10 d of both.
  expect(limitOf(gate.regularHigh)).toBeCloseTo(75 / 9, 6);
  expect(limitOf(gate.eventHigh)).toBeCloseTo(25, 6);
  expect(limitOf(yard.regularHigh)).toBeCloseTo(10, 6);
  expect(limitOf(yard.eventHigh)).toBeCloseTo(10, 6);

  const global = acrossCameras(GRID, [gate, yard]);
  const rows = keptEstimates(GRID, global);
  // What the cameras keep now: yard's 5 d (gate's own is not known, its oldest footage is an event), gate's 4 d of events.
  expect(rows.regularHigh.detail).toBe('5 d');
  expect(rows.eventHigh.detail).toBe('4 d');
  // While a change is not saved, what is expected too: the cameras' range.
  const preview = keptEstimates(GRID, acrossCameras(GRID, [gate, yard], { preview: true }));
  expect(preview.regularHigh.detail).toBe('5 d, 8 to 10 d expected');
  expect(preview.eventHigh.detail).toBe('4 d, 10 to 25 d expected');
  // The range's ends are the cameras' own rows.
  expect(global.eventHigh.shortest).toBeCloseTo(limitOf(yard.eventHigh) ?? NaN, 6);
  expect(limitOf(global.eventHigh)).toBeCloseTo(limitOf(gate.eventHigh) ?? NaN, 6);

  // Pooled, the share of both cameras together holds 8 d of events, no more than continuous footage: 10 d for both
  // rows, a number gate's own panel never shows.
  const was = keptEstimates(GRID, pooled());
  expect(was.eventHigh.detail).toBe('4 d, 10 d expected');
  expect(preview.eventHigh.detail).not.toBe(was.eventHigh.detail);
  expect(preview.regularHigh.detail).not.toBe(was.regularHigh.detail);
});

test('cameras shown alike read one number; none worked out yet is not estimated, never pooled', () => {
  const same = storageOf([main('gate', 1, 3, 4), main('porch', 1, 3, 4)]);
  const rows = keptEstimates(
    GRID,
    acrossCameras(GRID, [numbersOf('gate', same), numbersOf('porch', same)], { preview: true }),
  );
  expect(rows.eventHigh.detail).toBe('4 d, 25 d expected');
  const none = acrossCameras(GRID, []);
  expect(formatKept(none.regularHigh)).toBe('Not estimated yet');
  expect(formatKept(none.eventHigh)).toBe('Not estimated yet');
});

test('a Max allocated event row whose share gains nothing says why; one that gains says nothing more', () => {
  const yard = keptEstimates(GRID, numbersOf('yard'));
  const gate = keptEstimates(GRID, numbersOf('gate'));
  expect(yard.eventHigh.note).toBe("Share full at this camera's event rate");
  expect(gate.eventHigh.note).toBeUndefined();
  // Continuous rows never carry it.
  expect(yard.regularHigh.note).toBeUndefined();
});

test('a camera with no event rate measured says so on its event row', () => {
  const quiet = storageOf([main('shed', 0, 3, null)]);
  expect(keptEstimates(GRID, numbersOf('shed', quiet)).eventHigh.note).toBe(
    'No event rate measured yet',
  );
});

test('on the global page the line says every camera, and only when no camera gains', () => {
  const full = storageOf([main('yard', 5, 5, null), main('drive', 6, 5, null)]);
  const all = keptEstimates(
    GRID,
    acrossCameras(GRID, [numbersOf('yard', full), numbersOf('drive', full)]),
  );
  expect(all.eventHigh.note).toBe("Share full at every camera's event rate");
  const mixed = keptEstimates(GRID, acrossCameras(GRID, [numbersOf('gate'), numbersOf('yard')]));
  expect(mixed.eventHigh.note).toBeUndefined();
});

test("the timeline's continuous run tips why events draw no run of their own", () => {
  const yard = numbersOf('yard');
  const tips = Object.values(
    laneTips('high', ['regularHigh', 'eventHigh'], yard.regularHigh, yard.eventHigh, null, at),
  );
  expect(tips.length).toBeGreaterThan(0);
  expect(tips.every((tip) => tip.line.endsWith(". Share full at this camera's event rate"))).toBe(
    true,
  );
  const gate = numbersOf('gate');
  const gains = Object.values(
    laneTips('high', ['regularHigh', 'eventHigh'], gate.regularHigh, gate.eventHigh, null, at),
  );
  expect(gains.some((tip) => tip.line.includes('Share full'))).toBe(false);
});

test('the grid draws the line under the row, muted, and the row is described by it', () => {
  const { container } = render(
    <RetentionGrid
      grid={GRID}
      presets={false}
      estimates={keptEstimates(GRID, numbersOf('yard'))}
      onChange={() => undefined}
    />,
  );
  const row = container.querySelector('[data-cell="eventHigh"]');
  expect(row?.querySelector('[data-note]')?.textContent).toBe(
    "Share full at this camera's event rate",
  );
  expect(container.querySelector('[data-cell="regularHigh"] [data-note]')).toBeNull();
});
