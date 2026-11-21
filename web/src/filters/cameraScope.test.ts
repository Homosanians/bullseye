import { expect, test } from 'vitest';
import type { FilterCondition, SavedFilter } from '../api/types';
import { filterIncludesCamera } from './cameraScope';

const filter = (all: FilterCondition[] | null): SavedFilter => ({
  id: 'f',
  name: 'F',
  visibility: 'private',
  builtIn: null,
  ownerUserId: 'u1',
  createdBy: 'u1',
  conditions: all === null ? null : { version: 1, all },
  revision: 1,
  created: '',
  updated: '',
  hiddenCameras: 0,
});

const camera = (include: string[], leaveOut: string[] = [], hidden = 0): FilterCondition => ({
  kind: 'camera',
  include,
  leaveOut,
  ...(hidden > 0 ? { hidden } : {}),
});

test('no camera condition is every camera', () => {
  expect(filterIncludesCamera(filter([]), 'gate')).toBe(true);
  expect(
    filterIncludesCamera(filter([{ kind: 'label', include: ['person'], leaveOut: [] }]), 'gate'),
  ).toBe(true);
});

test('some cameras include only those', () => {
  expect(filterIncludesCamera(filter([camera(['gate', 'yard'])]), 'gate')).toBe(true);
  expect(filterIncludesCamera(filter([camera(['yard'])]), 'gate')).toBe(false);
});

test('all except leaves the listed ones out', () => {
  expect(filterIncludesCamera(filter([camera([], ['gate'])]), 'gate')).toBe(false);
  expect(filterIncludesCamera(filter([camera([], ['yard'])]), 'gate')).toBe(true);
  expect(filterIncludesCamera(filter([camera(['gate'], ['gate'])]), 'gate')).toBe(false);
});

test('an OR group includes the camera when one of its branches does', () => {
  const places: FilterCondition = {
    kind: 'any_of',
    groups: [
      [camera(['yard'])],
      [camera(['gate']), { kind: 'zone', include: [{ id: 'path' }], leaveOut: [] }],
    ],
  };
  expect(filterIncludesCamera(filter([places]), 'gate')).toBe(true);
  expect(filterIncludesCamera(filter([places]), 'door')).toBe(false);
});

// The box strips cameras I can't see from both lists into one count: undecided is kept.
test("all except a camera I can't see keeps every camera I see", () => {
  // "All cameras except Gantry", read by someone who can't see Gantry.
  expect(filterIncludesCamera(filter([camera([], [], 1)]), 'gate')).toBe(true);
  expect(filterIncludesCamera(filter([camera([], ['yard'], 1)]), 'gate')).toBe(true);
  expect(filterIncludesCamera(filter([camera([], ['gate'], 1)]), 'gate')).toBe(false);
});

test("only cameras I can't see is kept too: the lists left cannot decide", () => {
  // "Only Gantry", read by someone who can't see Gantry: the same stripped form.
  expect(filterIncludesCamera(filter([camera([], [], 2)]), 'gate')).toBe(true);
  // A camera I see in the include list still decides.
  expect(filterIncludesCamera(filter([camera(['yard'], [], 1)]), 'gate')).toBe(false);
  expect(filterIncludesCamera(filter([camera(['gate'], [], 1)]), 'gate')).toBe(true);
});

test('a filter this release cannot read is kept', () => {
  expect(filterIncludesCamera(filter(null), 'gate')).toBe(true);
});
