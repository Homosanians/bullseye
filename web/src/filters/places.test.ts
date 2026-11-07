import { expect, test } from 'vitest';
import type { FilterCondition } from '../api/types';
import { mockPasses } from '../api/mockFilters';
import { convertZones, placesOf, placesSummary, withPlaces } from './places';

const FENCE_OR_DUNE = { whole: ['fence'], zoned: { drive: ['z-drive'] } };

test('whole-picture cameras alone are one camera condition', () => {
  expect(withPlaces([], { whole: ['fence', 'gate'], zoned: {} })).toEqual([
    { kind: 'camera', include: ['fence', 'gate'], leaveOut: [] },
  ]);
  expect(withPlaces([], { whole: [], zoned: {} })).toEqual([]);
});

test('a camera with zones is an OR group: across cameras it is OR, never camera AND zone', () => {
  const all = withPlaces([{ kind: 'label', include: ['person'], leaveOut: [] }], FENCE_OR_DUNE);
  expect(all).toEqual([
    {
      kind: 'any_of',
      groups: [
        [{ kind: 'camera', include: ['fence'], leaveOut: [] }],
        [
          { kind: 'camera', include: ['drive'], leaveOut: [] },
          { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
        ],
      ],
    },
    { kind: 'label', include: ['person'], leaveOut: [] },
  ]);
  // It round-trips: loaded back, it is the same places.
  expect(placesOf(all).places).toEqual(FENCE_OR_DUNE);
  expect(withPlaces(all, placesOf(all).places)).toEqual(all);
});

test('whole picture on Fence or the Dune zone on Dune matches the right events', () => {
  const conditions = { version: 1, all: withPlaces([], FENCE_OR_DUNE) };
  const event = (cameraId: string, zones: string[]) => ({
    cameraId,
    source: 'server_analytics',
    kind: 'person',
    label: 'person',
    score: 0.9,
    start: '2026-11-06T10:00:00Z',
    zones,
  });
  expect(mockPasses(conditions, event('fence', []))).toBe(true);
  expect(mockPasses(conditions, event('drive', ['z-drive']))).toBe(true);
  expect(mockPasses(conditions, event('drive', []))).toBe(false);
  expect(mockPasses(conditions, event('gate', []))).toBe(false);
});

test('the hidden count of a camera condition is kept when its places are written again', () => {
  const all: FilterCondition[] = [{ kind: 'camera', include: ['fence'], leaveOut: [], hidden: 2 }];
  expect(withPlaces(all, { whole: ['fence', 'gate'], zoned: {} })).toEqual([
    { kind: 'camera', include: ['fence', 'gate'], leaveOut: [], hidden: 2 },
  ]);
});

test('a separate zone condition of an older filter is never lost: kept apart, and converted on asking', () => {
  const legacy: FilterCondition[] = [
    { kind: 'camera', include: ['fence', 'drive'], leaveOut: [] },
    { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
  ];
  const read = placesOf(legacy);
  expect(read.places).toEqual({ whole: ['fence', 'drive'], zoned: {} });
  expect(read.legacyZones).toBe(1);
  // Writing the cameras again leaves the zone condition as it was.
  expect(withPlaces(legacy, read.places)[1]).toBe(legacy[1]);
  // Converting gives the same events: a camera AND a zone is that zone on its camera.
  const zones = new Map([['z-drive', { name: 'Dune', cameraId: 'drive' }]]);
  expect(convertZones(legacy, zones)).toEqual(
    withPlaces([], { whole: [], zoned: { drive: ['z-drive'] } }),
  );
  // Zones by name, or left out: not converted (null), shown read-only.
  expect(
    convertZones([{ kind: 'zone', include: [{ name: 'Porch' }], leaveOut: [] }], zones),
  ).toBeNull();
});

test('the summary reads the OR across cameras', () => {
  expect(
    placesSummary(FENCE_OR_DUNE, {
      camera: (id) => ({ fence: 'Fence', drive: 'Dune' })[id] ?? id,
      zone: (id) => ({ 'z-drive': 'Dune' })[id] ?? id,
    }),
  ).toBe('Fence, whole picture or Dune, in the Dune zone');
});

test('converting is never offered where it would widen the filter', () => {
  const zones = new Map([
    ['z-drive', { name: 'Dune', cameraId: 'drive' }],
    ['z-porch', { name: 'Porch', cameraId: 'door' }],
  ]);
  // Beside the cameras' own OR group: the cameras it allows are not one list.
  const grouped = [
    ...withPlaces([], { whole: ['fence'], zoned: { drive: ['z-drive'] } }),
    { kind: 'zone', include: [{ id: 'z-porch' }], leaveOut: [] },
  ] as FilterCondition[];
  expect(convertZones(grouped, zones)).toBeNull();
  // Every zone on a camera the filter leaves out: nothing would be left to limit.
  const none: FilterCondition[] = [
    { kind: 'camera', include: ['fence'], leaveOut: [] },
    { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
  ];
  expect(convertZones(none, zones)).toBeNull();
});

test('picking zones keeps a camera left out ("All except") beside the group', () => {
  const all: FilterCondition[] = [{ kind: 'camera', include: [], leaveOut: ['yard'] }];
  const written = withPlaces(all, { whole: [], zoned: { drive: ['z-drive'] } });
  expect(written).toContainEqual({ kind: 'camera', include: [], leaveOut: ['yard'] });
  expect(written.some((one) => one.kind === 'any_of')).toBe(true);
});
