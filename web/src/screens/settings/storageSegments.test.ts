import { expect, test } from 'vitest';
import type { StorageHealth, StreamEstimate } from '../../api/types';
import { cameraColor, cameraFootage, oldestFootage, storageSegments } from './storageSegments';

const GB = 1e9;
const format = (bytes: number) => `${Math.round(bytes / GB)} GB`;

function stream(
  cameraId: string,
  kind: 'main' | 'sub',
  usedGb: number,
  oldest: string | null = null,
): StreamEstimate {
  return {
    cameraId,
    stream: kind,
    budgetBytes: 100 * GB,
    usedBytes: usedGb * GB,
    bytesPerDay: GB,
    estimatedDays: 10,
    oldest,
    settled: false,
  };
}

function storage(streams: StreamEstimate[], usedGb: number): StorageHealth {
  return {
    limitBytes: 1000 * GB,
    usedBytes: usedGb * GB,
    filesystemBytes: 1500 * GB,
    reachDays: 20,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'space',
    streams,
    deletedCameras: [],
  };
}

const names = new Map([
  ['a', 'Gate'],
  ['b', 'Yard'],
]);

const two = storage(
  [stream('a', 'main', 30), stream('a', 'sub', 10), stream('b', 'main', 20), stream('b', 'sub', 5)],
  65,
);

test('by quality: high quality, low quality and free, from the main and sub streams', () => {
  const segments = storageSegments(two, { view: 'quality', names, format });

  expect(segments.map((s) => [s.key, s.label, s.value / GB])).toEqual([
    ['high', 'High quality', 50],
    ['low', 'Low quality', 15],
    ['free', 'Free', 935],
  ]);
  expect(segments[0]?.color).toBe('var(--color-quality-high)');
  expect(segments[1]?.color).toBe('var(--color-quality-low)');
});

test('by quality: what the streams do not account for is other data', () => {
  const segments = storageSegments(storage(two.streams, 70), { view: 'quality', names, format });

  expect(segments.map((s) => [s.key, s.value / GB])).toEqual([
    ['high', 50],
    ['low', 15],
    ['other', 5],
    ['free', 930],
  ]);
});

test('without per-stream figures one recordings segment is drawn', () => {
  const segments = storageSegments(storage([], 65), { view: 'quality', names, format });

  expect(segments.map((s) => [s.key, s.value / GB])).toEqual([
    ['recordings', 65],
    ['free', 935],
  ]);
});

test('by camera: one segment per camera, largest first, each with its high and low split', () => {
  const segments = storageSegments(two, { view: 'camera', names, format });

  expect(segments.map((s) => [s.label, s.value / GB])).toEqual([
    ['Gate', 40],
    ['Yard', 25],
    ['Free', 935],
  ]);
  expect(segments[0]?.detail).toBe('High quality 30 GB, low quality 10 GB');
  expect(segments[1]?.detail).toBe('High quality 20 GB, low quality 5 GB');
});

test('a deleted camera is named as it was, or by its id, and said to be deleted', () => {
  const withDeleted: StorageHealth = {
    ...storage(
      [
        ...two.streams,
        stream('c', 'main', 8),
        stream('nvt-3', 'main', 4),
        stream('nvt-3', 'sub', 1),
      ],
      78,
    ),
    deletedCameras: [
      { cameraId: 'c', name: 'Bakery', deletedAt: '2026-10-20T08:00:00.000Z' },
      { cameraId: 'nvt-3', name: null, deletedAt: '2026-10-01T08:00:00.000Z' },
    ],
  };

  const segments = storageSegments(withDeleted, { view: 'camera', names, format });

  expect(segments.map((s) => s.label)).toEqual([
    'Gate',
    'Yard',
    'Bakery (deleted)',
    'nvt-3 (deleted)',
    'Free',
  ]);
});

test('a camera keeps its colour whatever the sizes are', () => {
  const grown = storage(
    [stream('a', 'main', 3), stream('a', 'sub', 1), stream('b', 'main', 20), stream('b', 'sub', 5)],
    29,
  );

  const before = storageSegments(two, { view: 'camera', names, format });
  const after = storageSegments(grown, { view: 'camera', names, format });

  expect(before.find((s) => s.label === 'Gate')?.color).toBe('var(--color-camera-1)');
  expect(before.find((s) => s.label === 'Yard')?.color).toBe('var(--color-camera-2)');
  expect(after.find((s) => s.label === 'Gate')?.color).toBe('var(--color-camera-1)');
  expect(after.find((s) => s.label === 'Yard')?.color).toBe('var(--color-camera-2)');
  expect(after[0]?.label).toBe('Yard');
});

test('by camera: past six the rest are grouped as Others, and the colours cycle', () => {
  const streams = Array.from({ length: 9 }, (_, i) => {
    const id = `cam${String(i + 1)}`;
    return [stream(id, 'main', 90 - i * 10), stream(id, 'sub', 1)];
  }).flat();

  const segments = storageSegments(storage(streams, 400), {
    view: 'camera',
    names: new Map(),
    format,
  });

  expect(segments.map((s) => s.label)).toEqual([
    'cam1',
    'cam2',
    'cam3',
    'cam4',
    'cam5',
    'cam6',
    'Others',
    'Free',
  ]);
  const others = segments.find((s) => s.key === 'cameras-others');
  // cam7 to cam9: main 30, 20, 10 and three sub streams of 1.
  expect(others?.value).toBe(63 * GB);
  expect(others?.color).toBe('var(--color-usage-others)');
  expect(others?.detail).toBe('3 cameras. High quality 60 GB, low quality 3 GB');
});

test('named cameras never share a colour, however many cameras there are', () => {
  // Nine cameras; the first and the ninth by id are the two largest, so both are named.
  const sizes = [90, 1, 2, 3, 4, 5, 6, 7, 80];
  const streams = sizes.map((gb, i) => stream(`cam${String(i + 1)}`, 'main', gb));
  const options = { view: 'camera' as const, names: new Map<string, string>(), format };

  const segments = storageSegments(storage(streams, 200), options);
  const named = segments.filter((s) => s.key.startsWith('camera-'));
  const rows = cameraFootage(storage(streams, 200), options.names);

  expect(named.map((s) => s.label)).toEqual(['cam1', 'cam9', 'cam8', 'cam7', 'cam6', 'cam5']);
  expect(new Set(named.map((s) => s.color)).size).toBe(named.length);
  // By id among the named: cam1, cam5, cam6, cam7, cam8, cam9.
  expect(named.find((s) => s.label === 'cam1')?.color).toBe('var(--color-camera-1)');
  expect(named.find((s) => s.label === 'cam9')?.color).toBe('var(--color-camera-6)');
  // The hover table and the legend read the same colour.
  for (const segment of named) {
    expect(rows.find((row) => row.label === segment.label)?.color).toBe(segment.color);
  }
  expect(rows.find((row) => row.id === 'cam2')?.color).toBe('var(--color-usage-others)');
});

test('the camera colours cycle past eight', () => {
  expect(cameraColor(0)).toBe('var(--color-camera-1)');
  expect(cameraColor(7)).toBe('var(--color-camera-8)');
  expect(cameraColor(8)).toBe('var(--color-camera-1)');
  expect(cameraColor(10)).toBe('var(--color-camera-3)');
});

test('the Storage tab reading names the free space under the limit and the space kept free', () => {
  const segments = storageSegments(two, { view: 'quality', names, format, detailed: true });

  expect(segments.map((s) => s.label)).toEqual([
    'High quality',
    'Low quality',
    'Free under the limit',
    'Kept free by the limit',
  ]);
  expect(segments.at(-1)?.hatched).toBe(true);
  expect(segments.at(-1)?.value).toBe(500 * GB);
});

test('the oldest footage is the earliest start over all streams', () => {
  expect(
    oldestFootage([
      stream('a', 'main', 1, '2026-10-20T10:00:00Z'),
      stream('a', 'sub', 1, '2026-10-19T10:00:00Z'),
      stream('b', 'main', 1, null),
    ]),
  ).toBe('2026-10-19T10:00:00Z');
  expect(oldestFootage([stream('a', 'main', 1)])).toBeNull();
});

test('with every total zero the bar still has its segments, all empty but free', () => {
  const empty = { ...storage([stream('a', 'main', 0), stream('a', 'sub', 0)], 0), limitBytes: 0 };

  for (const view of ['quality', 'camera'] as const) {
    const segments = storageSegments(empty, { view, names, format });
    expect(segments.length).toBeGreaterThan(0);
    expect(segments.every((s) => s.value === 0)).toBe(true);
    expect(segments.every((s) => Number.isFinite(s.value))).toBe(true);
  }
});

/** A stream that keeps event footage: `eventGb` of it, or none of its mode's (null). */
function withEvents(estimate: StreamEstimate, eventGb: number | null): StreamEstimate {
  return { ...estimate, eventUsedBytes: eventGb === null ? null : eventGb * GB };
}

const keeping = storage(
  [
    withEvents(stream('a', 'main', 30), 8),
    withEvents(stream('a', 'sub', 10), 4),
    withEvents(stream('b', 'main', 20), 2),
    withEvents(stream('b', 'sub', 5), null),
  ],
  65,
);

test('with the event mode off everywhere both views are as they were', () => {
  const off = storage(
    two.streams.map((s) => ({ ...s, eventUsedBytes: null, eventBytesPerDay: GB / 10 })),
    65,
  );

  for (const view of ['quality', 'camera'] as const) {
    expect(storageSegments(off, { view, names, format })).toEqual(
      storageSegments(two, { view, names, format }),
    );
  }
});

test('by quality: each quality is split into its regular footage and the event footage its mode keeps', () => {
  const segments = storageSegments(keeping, { view: 'quality', names, format });

  expect(segments.map((s) => [s.key, s.label, s.value / GB, s.events])).toEqual([
    ['high', 'High quality', 40, undefined],
    ['high-events', 'High quality events', 10, 'high'],
    ['low', 'Low quality', 11, undefined],
    ['low-events', 'Low quality events', 4, 'low'],
    ['free', 'Free', 935, undefined],
  ]);
  expect(segments[1]?.color).toBe('var(--color-quality-high-event)');
  expect(segments[3]?.color).toBe('var(--color-quality-low-event)');
});

test('by quality: a quality whose mode keeps none of it has no event group', () => {
  const highOnly = storage(
    [withEvents(stream('a', 'main', 30), 8), withEvents(stream('a', 'sub', 10), null)],
    40,
  );

  const segments = storageSegments(highOnly, { view: 'quality', names, format });

  expect(segments.map((s) => s.key)).toEqual(['high', 'high-events', 'low', 'free']);
});

test('by camera: a camera keeping event footage is its regular part and its event parts, under one legend entry of its name and total', () => {
  const segments = storageSegments(keeping, { view: 'camera', names, format });

  const gate = segments.find((s) => s.label === 'Gate');
  expect(gate?.value).toBe(40 * GB);
  expect(gate?.parts?.map((p) => [p.key, p.value / GB, p.events])).toEqual([
    ['regular', 28, undefined],
    ['events-high', 8, 'high'],
    ['events-low', 4, 'low'],
  ]);
  // The legend names it and its total only: no note.
  expect(gate).not.toHaveProperty('note');
  expect(gate?.detail).toBe('High quality 30 GB, low quality 10 GB. Events: HQ 8 GB, LQ 4 GB');

  // The yard keeps only high quality event footage.
  const yard = segments.find((s) => s.label === 'Yard');
  expect(yard?.parts?.map((p) => p.key)).toEqual(['regular', 'events-high']);
  expect(yard).not.toHaveProperty('note');
});

test('by camera: a camera whose mode keeps no event footage stays one plain segment', () => {
  const mixed = storage(
    [
      withEvents(stream('a', 'main', 30), 8),
      withEvents(stream('a', 'sub', 10), 4),
      stream('b', 'main', 20),
      stream('b', 'sub', 5),
    ],
    65,
  );

  const yard = storageSegments(mixed, { view: 'camera', names, format }).find(
    (s) => s.label === 'Yard',
  );

  expect(yard?.parts).toBeUndefined();
  expect(yard).not.toHaveProperty('note');
  expect(yard?.detail).toBe('High quality 20 GB, low quality 5 GB');
});

test('by camera: the cameras grouped as Others add up their event footage', () => {
  const streams = Array.from({ length: 8 }, (_, i) => {
    const id = `cam${String(i + 1)}`;
    return [withEvents(stream(id, 'main', 90 - i * 10), 3), withEvents(stream(id, 'sub', 1), 1)];
  }).flat();

  const segments = storageSegments(storage(streams, 400), {
    view: 'camera',
    names: new Map(),
    format,
  });

  // cam7 and cam8: main 30 and 20, sub 1 and 1; 3 + 3 high and 1 + 1 low quality event footage.
  const others = segments.find((s) => s.key === 'cameras-others');
  expect(others?.parts?.map((p) => p.value / GB)).toEqual([44, 6, 2]);
  expect(others).not.toHaveProperty('note');
});

test('each camera row, largest first, wears its colour on the bar: its own when named there, the Others colour past six', () => {
  const streams = Array.from({ length: 8 }, (_, i) => {
    const id = `cam${String(i + 1)}`;
    return [withEvents(stream(id, 'main', 90 - i * 10), i === 0 ? 3 : null), stream(id, 'sub', 1)];
  }).flat();

  const rows = cameraFootage(storage(streams, 400), names);

  expect(rows.map((row) => row.id)).toEqual([
    'cam1',
    'cam2',
    'cam3',
    'cam4',
    'cam5',
    'cam6',
    'cam7',
    'cam8',
  ]);
  expect(rows[0]).toMatchObject({
    label: 'cam1',
    deleted: false,
    color: 'var(--color-camera-1)',
    main: 90 * GB,
    sub: GB,
    eventsHigh: 3 * GB,
    eventsLow: null,
  });
  expect(rows[5]?.color).toBe('var(--color-camera-6)');
  expect(rows[6]?.color).toBe('var(--color-usage-others)');
  expect(rows[7]?.color).toBe('var(--color-usage-others)');
});
