import { expect, test } from 'vitest';
import type { FilterPlace, SavedFilter } from '../api/types';
import { pickerOptions } from '../feed/FeedPicker';
import { CORE_GROUPS, filterSections, groupOf } from './filterGroups';
import { filterLists } from './useFilters';

function filter(id: string, extra: Partial<SavedFilter> = {}): SavedFilter {
  return {
    id,
    name: id,
    visibility: 'private',
    builtIn: null,
    ownerUserId: 'me',
    createdBy: 'me',
    conditions: { version: 1, all: [] },
    revision: 1,
    created: '',
    updated: '',
    hiddenCameras: 0,
    ...extra,
  };
}

const ALL = filter('all', {
  name: 'All events',
  builtIn: 'all_events',
  visibility: 'public',
  ownerUserId: null,
  group: 'system',
});
const DETECTIONS = filter('det', {
  name: 'Detections',
  builtIn: 'detections',
  visibility: 'public',
  ownerUserId: null,
  group: 'system',
});
const FOOTAGE = filter('footage', {
  name: 'Bullseye detections, footage kept',
  visibility: 'public',
  ownerUserId: null,
  group: 'shared',
});
const ALARMS = filter('alarms', {
  name: 'Camera alarms',
  visibility: 'public',
  ownerUserId: null,
  group: 'shared',
});
const DUNE = filter('dune', { name: 'Dune', group: 'mine' });
const GARDEN = filter('garden', { name: 'Garden', group: 'mine' });

const names = (sections: ReturnType<typeof filterSections>) =>
  sections.map((section) => [section.id, section.filters.map((one) => one.name)]);

test('System first in its fixed order, then Mine, then Shared, in the order given', () => {
  const sections = filterSections([FOOTAGE, DUNE, DETECTIONS, ALARMS, ALL, GARDEN]);
  expect(names(sections)).toEqual([
    ['system', ['All events', 'Detections']],
    ['mine', ['Dune', 'Garden']],
    ['shared', ['Bullseye detections, footage kept', 'Camera alarms']],
  ]);
  expect(sections.map((section) => section.label)).toEqual([null, 'Mine', 'Shared']);
});

test('no empty group and no filter twice', () => {
  const sections = filterSections([ALL, ALL, DUNE, DUNE]);
  expect(names(sections)).toEqual([
    ['system', ['All events']],
    ['mine', ['Dune']],
  ]);
});

test("a module's group takes its place by order, then id; one unknown falls back to the core's", () => {
  const assigned = filter('task', { name: 'Gate task', group: 'assigned' });
  const lost = filter('lost', {
    name: 'Lost',
    group: 'gone',
    visibility: 'public',
    ownerUserId: null,
  });
  const groups = [
    ...CORE_GROUPS,
    { id: 'assigned', label: 'Assigned to me', order: 150 },
    { id: 'archive', label: 'Archive', order: 150 },
  ];
  expect(names(filterSections([assigned, ALARMS, DUNE, lost, ALL], groups))).toEqual([
    ['system', ['All events']],
    ['mine', ['Dune']],
    ['assigned', ['Gate task']],
    ['shared', ['Camera alarms', 'Lost']],
  ]);
});

test('an older box that says no group: grouped as the box would', () => {
  expect(
    groupOf({ builtIn: 'system:camera_offline', visibility: 'public', ownerUserId: null }),
  ).toBe('system');
  expect(groupOf({ builtIn: null, visibility: 'public', ownerUserId: null })).toBe('shared');
  expect(groupOf({ builtIn: null, visibility: 'private', ownerUserId: 'me' }, 'me')).toBe('mine');
  expect(groupOf({ builtIn: null, visibility: 'private', ownerUserId: 'ann' }, 'me')).toBe('other');
});

const lists = (places: FilterPlace[]) =>
  filterLists({
    loaded: true,
    failed: false,
    filters: [ALL, DETECTIONS, FOOTAGE, ALARMS, DUNE, GARDEN],
    others: [],
    places,
  });

test('a pinned public filter stays in Shared, below System (the unsorted picker)', () => {
  const options = pickerOptions(
    lists([{ filterId: 'footage', position: 0, pinned: true, hidden: false }]),
    'detections',
  );
  expect(options.map((option) => option.label)).toEqual([
    'All events',
    'Detections',
    'Dune',
    'Garden',
    'Bullseye detections, footage kept',
    'Camera alarms',
  ]);
  expect(options.map((option) => option.groupLabel)).toEqual([
    null,
    null,
    'Mine',
    'Mine',
    'Shared',
    'Shared',
  ]);
});

test('pinned first inside a group, then my order', () => {
  const options = pickerOptions(
    lists([
      { filterId: 'dune', position: 0, pinned: false, hidden: false },
      { filterId: 'garden', position: 1, pinned: true, hidden: false },
    ]),
    'all',
  );
  expect(options.filter((option) => option.group === 'mine').map((option) => option.label)).toEqual(
    ['Garden', 'Dune'],
  );
});

test('a hidden filter chosen is listed in its own place, not moved to the end', () => {
  const places = [
    { filterId: 'dune', position: 0, pinned: false, hidden: true },
    { filterId: 'garden', position: 1, pinned: false, hidden: false },
  ];
  expect(pickerOptions(lists(places), 'detections').map((option) => option.label)).not.toContain(
    'Dune',
  );
  expect(pickerOptions(lists(places), 'filter:dune').map((option) => option.label)).toEqual([
    'All events',
    'Detections',
    'Dune',
    'Garden',
    'Bullseye detections, footage kept',
    'Camera alarms',
  ]);
});
