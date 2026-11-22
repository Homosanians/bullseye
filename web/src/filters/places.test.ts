import { expect, test } from 'vitest';
import type { FilterCondition } from '../api/types';
import { mockPasses } from '../api/mockFilters';
import {
  conditionCount,
  convertLegacy,
  placesCarryLabel,
  placesOf,
  placesWithoutLabel,
  placesSummary,
  withPlaces,
  withPlacesSynced,
  type Places,
} from './places';

const FENCE_OR_DUNE: Places = {
  whole: ['fence'],
  zoned: { drive: ['z-drive'] },
  moving: false,
};
const ZONES = new Map([
  ['z-drive', { name: 'Dune', cameraId: 'drive' }],
  ['z-path', { name: 'Path', cameraId: 'drive' }],
  ['z-porch', { name: 'Porch', cameraId: 'door' }],
  ['z-gate-porch', { name: 'PORCH', cameraId: 'gate' }],
]);

test('whole-picture cameras alone are one camera condition', () => {
  expect(withPlaces([], { whole: ['fence', 'gate'], zoned: {}, moving: false })).toEqual([
    { kind: 'camera', include: ['fence', 'gate'], leaveOut: [] },
  ]);
  expect(withPlaces([], { whole: [], zoned: {}, moving: false })).toEqual([]);
});

test('a camera with zones is an OR group: across cameras it is OR, never camera AND zone', () => {
  const all = withPlaces([], FENCE_OR_DUNE);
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
  ]);
  // It round-trips: loaded back, it is the same places.
  expect(placesOf(all).places).toEqual(FENCE_OR_DUNE);
  expect(withPlaces(all, placesOf(all).places)).toEqual(all);
});

test('a zoned group carries the object condition, so the object in the zone is the one with the label', () => {
  const person: FilterCondition = { kind: 'label', include: ['person'], leaveOut: [] };
  const all = withPlaces([person], FENCE_OR_DUNE);
  expect(all).toEqual([
    {
      kind: 'any_of',
      groups: [
        // The whole picture binds no object: no copy (only a least confidence needs one, F7).
        [{ kind: 'camera', include: ['fence'], leaveOut: [] }],
        [
          { kind: 'camera', include: ['drive'], leaveOut: [] },
          { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
          person,
        ],
      ],
    },
    person,
  ]);
  expect(placesOf(all).places).toEqual(FENCE_OR_DUNE);
  // The Objects card changes the label: the groups follow it.
  const car: FilterCondition = { kind: 'label', include: ['car'], leaveOut: [] };
  const synced = withPlacesSynced(all.map((one) => (one.kind === 'label' ? car : one)));
  expect(JSON.stringify(synced)).not.toContain('person');
  // Taken away: out of the groups too.
  expect(JSON.stringify(withPlacesSynced(all.filter((one) => one.kind !== 'label')))).not.toContain(
    'label',
  );
});

test('the object condition is copied only where it changes the events', () => {
  const any: FilterCondition = { kind: 'label', include: [], leaveOut: [] };
  expect(JSON.stringify(withPlaces([any], FENCE_OR_DUNE)[0])).not.toContain('label');
  const least: FilterCondition = { kind: 'label', include: [], leaveOut: [], minConfidence: 0.4 };
  const group = withPlaces([least], FENCE_OR_DUNE)[0];
  expect(group?.kind === 'any_of' && group.groups.every((one) => one.includes(least))).toBe(true);
});

test('a filter saved without the copies is never narrowed by an edit elsewhere, only by Where', () => {
  const person: FilterCondition = { kind: 'label', include: ['person'], leaveOut: [] };
  const old: FilterCondition[] = [...withPlaces([], FENCE_OR_DUNE), person];
  expect(placesWithoutLabel(old)).toBe(true);
  expect(withPlacesSynced(old)).toEqual(old);
  const edited = withPlaces(old, { ...FENCE_OR_DUNE, moving: true });
  expect(placesCarryLabel(edited)).toBe(true);
  expect(placesWithoutLabel(edited)).toBe(false);
});

test('conditions are counted as the box counts them, OR-group members too', () => {
  expect(conditionCount(withPlaces([], FENCE_OR_DUNE))).toBe(4);
});

test('an older filter that would pass the 32-condition limit is kept as it is', () => {
  const many = new Map(
    Array.from({ length: 9 }, (_, at) => [
      `z${String(at)}`,
      { name: `Z${String(at)}`, cameraId: `c${String(at)}` },
    ]),
  );
  const legacy: FilterCondition[] = [
    { kind: 'label', include: ['person'], leaveOut: [] },
    { kind: 'zone', include: [...many.keys()].map((id) => ({ id })), leaveOut: [] },
    { kind: 'moving', zones: [...many.keys()].map((id) => ({ id })) },
  ];
  expect(convertLegacy(legacy, many)).toBeNull();
  const few = new Map([...many].slice(0, 3));
  const small: FilterCondition[] = [
    { kind: 'label', include: ['person'], leaveOut: [] },
    { kind: 'zone', include: [...few.keys()].map((id) => ({ id })), leaveOut: [] },
  ];
  expect(convertLegacy(small, few)).not.toBeNull();
});

test('only moving objects: inside each group over its zones, and on the whole picture with none', () => {
  const all = withPlaces([], { ...FENCE_OR_DUNE, moving: true });
  expect(all).toEqual([
    {
      kind: 'any_of',
      groups: [
        [
          { kind: 'camera', include: ['fence'], leaveOut: [] },
          { kind: 'moving', zones: [] },
        ],
        [
          { kind: 'camera', include: ['drive'], leaveOut: [] },
          { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
          { kind: 'moving', zones: [{ id: 'z-drive' }] },
        ],
      ],
    },
  ]);
  expect(placesOf(all).places.moving).toBe(true);
  // Off again: no moving anywhere.
  expect(withPlaces(all, FENCE_OR_DUNE)).toEqual(withPlaces([], FENCE_OR_DUNE));
});

test('only moving objects with whole pictures only, or no camera, is one moving beside them', () => {
  expect(withPlaces([], { whole: ['fence'], zoned: {}, moving: true })).toEqual([
    { kind: 'camera', include: ['fence'], leaveOut: [] },
    { kind: 'moving', zones: [] },
  ]);
  const anywhere = withPlaces([], { whole: [], zoned: {}, moving: true });
  expect(anywhere).toEqual([{ kind: 'moving', zones: [] }]);
  expect(placesOf(anywhere).places).toEqual({ whole: [], zoned: {}, moving: true });
});

test("the switch keeps the moving condition's own fields when the places are written again", () => {
  const moving: FilterCondition = {
    kind: 'moving',
    zones: [],
    wholeFrameWhenPtzAway: true,
    minScore: 0.4,
    days: Array.from({ length: 7 }, () => '1'.repeat(24)),
  };
  const all: FilterCondition[] = [{ kind: 'camera', include: ['fence'], leaveOut: [] }, moving];
  const zoned = withPlaces(all, { whole: ['fence'], zoned: { drive: ['z-drive'] }, moving: true });
  const group = zoned[0];
  expect(group?.kind === 'any_of' && group.groups[1]?.[2]).toEqual({
    ...moving,
    zones: [{ id: 'z-drive' }],
  });
  // Back to the whole picture: the same moving, its fields kept.
  expect(withPlaces(zoned, { whole: ['fence'], zoned: {}, moving: true })).toEqual(all);
  // Untouched, the very same list.
  expect(withPlaces(all, placesOf(all).places)).toEqual(all);
});

test('a moving condition over other zones than its group, or in some groups only, is not the places', () => {
  const odd: FilterCondition = {
    kind: 'any_of',
    groups: [
      [
        { kind: 'camera', include: ['drive'], leaveOut: [] },
        { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
        { kind: 'moving', zones: [{ id: 'z-path' }] },
      ],
    ],
  };
  expect(placesOf([odd]).places).toEqual({ whole: [], zoned: {}, moving: false });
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
  expect(withPlaces(all, { whole: ['fence', 'gate'], zoned: {}, moving: false })).toEqual([
    { kind: 'camera', include: ['fence', 'gate'], leaveOut: [], hidden: 2 },
  ]);
});

test('an older zone condition is moved into the cameras: that zone on its own camera', () => {
  const legacy: FilterCondition[] = [
    { kind: 'camera', include: ['fence', 'drive'], leaveOut: [] },
    { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] },
  ];
  expect(placesOf(legacy).legacyZones).toBe(1);
  // Writing the cameras again leaves the zone condition as it was.
  expect(withPlaces(legacy, placesOf(legacy).places)[1]).toBe(legacy[1]);
  expect(convertLegacy(legacy, ZONES)).toEqual(
    withPlaces([], { whole: [], zoned: { drive: ['z-drive'] }, moving: false }),
  );
});

test('a migrated Enters rule (zone, label and moving over the same zones) becomes the zones with the switch on, its fields kept', () => {
  const label: FilterCondition = {
    kind: 'label',
    include: ['person'],
    leaveOut: [],
    minConfidence: 0.6,
  };
  const legacy: FilterCondition[] = [
    { kind: 'camera', include: ['drive', 'door'], leaveOut: [] },
    {
      kind: 'zone',
      include: [{ id: 'z-drive' }, { id: 'z-porch' }],
      leaveOut: [],
      wholeFrameWhenPtzAway: true,
    },
    label,
    {
      kind: 'moving',
      zones: [{ id: 'z-drive' }, { id: 'z-porch' }],
      wholeFrameWhenPtzAway: true,
      minScore: 0.5,
      leaveOut: [{ id: 'z-path' }],
    },
  ];
  const moved = convertLegacy(legacy, ZONES);
  expect(moved).toEqual([
    {
      kind: 'any_of',
      groups: [
        [
          { kind: 'camera', include: ['drive'], leaveOut: [] },
          { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [], wholeFrameWhenPtzAway: true },
          label,
          {
            kind: 'moving',
            zones: [{ id: 'z-drive' }],
            wholeFrameWhenPtzAway: true,
            minScore: 0.5,
            leaveOut: [{ id: 'z-path' }],
          },
        ],
        [
          { kind: 'camera', include: ['door'], leaveOut: [] },
          { kind: 'zone', include: [{ id: 'z-porch' }], leaveOut: [], wholeFrameWhenPtzAway: true },
          label,
          {
            kind: 'moving',
            zones: [{ id: 'z-porch' }],
            wholeFrameWhenPtzAway: true,
            minScore: 0.5,
            leaveOut: [{ id: 'z-path' }],
          },
        ],
      ],
    },
    label,
  ]);
  expect(placesOf(moved ?? []).places).toEqual({
    whole: [],
    zoned: { drive: ['z-drive'], door: ['z-porch'] },
    moving: true,
  });
  // The editor's own writes keep the PTZ whole picture and the switch's fields.
  expect(withPlaces(moved ?? [], placesOf(moved ?? []).places)).toEqual(moved);
});

test('zones by name become the ids of that name, any case, inside the cameras picked', () => {
  const legacy: FilterCondition[] = [
    { kind: 'camera', include: ['door'], leaveOut: [] },
    { kind: 'zone', include: [{ name: 'porch' }], leaveOut: [] },
    { kind: 'moving', zones: [{ name: 'Porch' }] },
  ];
  expect(placesOf(convertLegacy(legacy, ZONES) ?? []).places).toEqual({
    whole: [],
    zoned: { door: ['z-porch'] },
    moving: true,
  });
  // No camera picked: every camera with a zone of that name.
  expect(
    placesOf(
      convertLegacy([{ kind: 'zone', include: [{ name: 'Porch' }], leaveOut: [] }], ZONES) ?? [],
    ).places.zoned,
  ).toEqual({ door: ['z-porch'], gate: ['z-gate-porch'] });
});

test('what cannot be moved without changing the events stays a condition of its own', () => {
  const zone: FilterCondition = { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [] };
  const cases: FilterCondition[][] = [
    // Nothing older.
    [{ kind: 'camera', include: ['drive'], leaveOut: [] }],
    // Zones left out; a zone not found; a name no zone has.
    [{ kind: 'zone', include: [], leaveOut: [{ id: 'z-drive' }] }],
    [{ kind: 'zone', include: [{ id: 'z-gone' }], leaveOut: [] }],
    [{ kind: 'zone', include: [{ name: 'Nowhere' }], leaveOut: [] }],
    // Two zone conditions.
    [zone, { kind: 'zone', include: [{ id: 'z-porch' }], leaveOut: [] }],
    // Moving over other zones; moving with no zone condition (it would add one).
    [zone, { kind: 'moving', zones: [{ id: 'z-porch' }] }],
    [{ kind: 'moving', zones: [{ id: 'z-drive' }] }],
    // Moving anywhere beside the zone: another filter.
    [zone, { kind: 'moving', zones: [] }],
    // Cameras left out; zones I may not see.
    [{ kind: 'camera', include: [], leaveOut: ['yard'] }, zone],
    [{ ...zone, hidden: 1 }],
    // Every zone on a camera the filter leaves out.
    [{ kind: 'camera', include: ['fence'], leaveOut: [] }, zone],
    // Beside the cameras' own group.
    [
      ...withPlaces([], FENCE_OR_DUNE),
      { kind: 'zone', include: [{ id: 'z-porch' }], leaveOut: [] },
    ],
  ];
  for (const all of cases) expect(convertLegacy(all, ZONES)).toBeNull();
});

test('the summary reads the OR across cameras, and says moving', () => {
  const names = {
    camera: (id: string) => ({ fence: 'Fence', drive: 'Dune' })[id] ?? id,
    zone: (id: string) => ({ 'z-drive': 'Dune' })[id] ?? id,
  };
  expect(placesSummary(FENCE_OR_DUNE, names)).toBe(
    'Fence, whole picture or Dune, in the Dune zone',
  );
  expect(placesSummary({ ...FENCE_OR_DUNE, moving: true }, names)).toBe(
    'Fence, whole picture or Dune, in the Dune zone, moving',
  );
});

test('picking zones keeps a camera left out ("All except") beside the group', () => {
  const all: FilterCondition[] = [{ kind: 'camera', include: [], leaveOut: ['yard'] }];
  const written = withPlaces(all, { whole: [], zoned: { drive: ['z-drive'] }, moving: false });
  expect(written).toContainEqual({ kind: 'camera', include: [], leaveOut: ['yard'] });
  expect(written.some((one) => one.kind === 'any_of')).toBe(true);
});

test('while the camera is turned a zone counts as its whole picture unless the filter stays silent', () => {
  // The default writes nothing: the box reads a zone with no flag as the whole picture while turned.
  const counted = withPlaces([], { ...FENCE_OR_DUNE, moving: true });
  expect(JSON.stringify(counted)).not.toContain('wholeFrameWhenPtzAway');
  expect(placesOf(counted).places.silentWhileTurned).toBeUndefined();

  // Stay silent: the zoned group's zone and moving say false; the whole-picture group has no zone.
  const silent = withPlaces([], { ...FENCE_OR_DUNE, moving: true, silentWhileTurned: true });
  const group = silent[0];
  expect(group?.kind === 'any_of' && group.groups[1]).toEqual([
    { kind: 'camera', include: ['drive'], leaveOut: [] },
    { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [], wholeFrameWhenPtzAway: false },
    { kind: 'moving', zones: [{ id: 'z-drive' }], wholeFrameWhenPtzAway: false },
  ]);
  expect(group?.kind === 'any_of' && group.groups[0]).toEqual([
    { kind: 'camera', include: ['fence'], leaveOut: [] },
    { kind: 'moving', zones: [] },
  ]);
  expect(placesOf(silent).places.silentWhileTurned).toBe(true);
  // Read back and written again: the very same conditions.
  expect(withPlaces(silent, placesOf(silent).places)).toEqual(silent);
  // Back to the default: the opt-out goes.
  expect(withPlaces(silent, { ...placesOf(silent).places, silentWhileTurned: false })).toEqual(
    counted,
  );
});

test('an older zone condition that stays silent while turned moves into the cameras with its choice', () => {
  const legacy: FilterCondition[] = [
    { kind: 'zone', include: [{ id: 'z-drive' }], leaveOut: [], wholeFrameWhenPtzAway: false },
  ];
  const moved = convertLegacy(legacy, ZONES) ?? [];
  expect(placesOf(moved).places).toEqual({
    whole: [],
    zoned: { drive: ['z-drive'] },
    moving: false,
    silentWhileTurned: true,
  });
});
