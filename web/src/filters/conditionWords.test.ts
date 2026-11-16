import i18next from 'i18next';
import { expect, test } from 'vitest';
import type { FilterCondition } from '../api/types';
import { combineWords } from './FilterFields';
import {
  SAME_OBJECT_HINT,
  conditionWords,
  filterSummary,
  impliedCameraNotes,
  orWords,
  sameObjectHint,
} from './conditionWords';

const NAMES = {
  camera: (id: string) => ({ fence: 'Fence', gate: 'Gate' })[id] ?? id,
  zone: (id: string) => ({ 'z-walk': 'Walkway' })[id] ?? id,
};

const FENCE: FilterCondition[] = [
  { kind: 'camera', include: ['fence'], leaveOut: [] },
  { kind: 'zone', include: [{ id: 'z-walk' }], leaveOut: [] },
  { kind: 'label', include: ['person', 'vehicle', 'animal'], leaveOut: [] },
];

test('a section says how it combines: Any with nothing ticked, any of its ticks, none of them', () => {
  expect(
    combineWords(i18next.getFixedT(null, 'core'), { include: [], leaveOut: [] }, 'include'),
  ).toBe('Any');
  expect(
    combineWords(i18next.getFixedT(null, 'core'), { include: ['gate'], leaveOut: [] }, 'include'),
  ).toBe('Any of these');
  expect(
    combineWords(i18next.getFixedT(null, 'core'), { include: [], leaveOut: ['gate'] }, 'leaveOut'),
  ).toBe('None of these');
});

test('the filter in one plain line: the parts all pass, the values in one are any of them', () => {
  expect(orWords(['person', 'vehicle', 'animal'])).toBe('person, vehicle or animal');
  expect(filterSummary(FENCE, NAMES)).toBe(
    'camera Fence, in the Walkway zone, person, vehicle or animal',
  );
  expect(filterSummary([], NAMES)).toBe('Every event');
});

test('zone and label on one filter are one object, and a camera a ticked zone implies adds nothing', () => {
  expect(sameObjectHint(FENCE)).toBe(SAME_OBJECT_HINT);
  expect(sameObjectHint(FENCE.slice(0, 2))).toBeNull();
  const zones = new Map([['z-walk', { name: 'Walkway', cameraId: 'fence' }]]);
  expect(impliedCameraNotes(FENCE, zones, NAMES.camera)).toEqual([
    'Walkway is on Fence, so the camera tick adds nothing',
  ]);
  const other = new Map([['z-walk', { name: 'Walkway', cameraId: 'gate' }]]);
  expect(impliedCameraNotes(FENCE, other, NAMES.camera)).toEqual([]);
});

test('a zone is said by its name and its camera, never its id', () => {
  expect(
    conditionWords(
      { kind: 'zone', include: [{ id: 'z-walk' }], leaveOut: [] },
      NAMES.camera,
      () => 'Walkway on Fence',
    ),
  ).toBe('Zones: Walkway on Fence');
});

test("a module's condition is said in its module's words, and by its kind's name without them, never a code (1g)", () => {
  const attribute: FilterCondition = {
    kind: 'attribute',
    attribute: 'upper_color',
    values: ['red'],
  };
  expect(conditionWords(attribute)).toBe('Appearance');
  expect(
    conditionWords(attribute, undefined, undefined, {
      attribute: {
        name: 'Appearance',
        line: () => 'Top colour: red',
        summary: () => 'top colour red',
        explain: () => ({ label: 'Top colour: red', value: '' }),
      },
    }),
  ).toBe('Top colour: red');
});
