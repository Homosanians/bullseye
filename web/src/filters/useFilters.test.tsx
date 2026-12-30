import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { ApiContext } from '../api/context';
import { FAKE_FILTERS, fakeFeedBox } from '../feed/feedFakeBox';
import type { SavedFilter } from '../api/types';
import { MODULES_CHANGED } from '../modules/useModules';
import { filterLists, placesWith, useFilters } from './useFilters';

const SYSTEM: SavedFilter = {
  ...(FAKE_FILTERS[2] as SavedFilter),
  id: 'system-offline',
  name: 'Camera offline',
  builtIn: 'system:camera_offline',
};

test('the lists: All events and Detections first, then mine pinned first and in my order, hidden apart, system ones apart', () => {
  const [all, detections, door, mine] = FAKE_FILTERS as [
    SavedFilter,
    SavedFilter,
    SavedFilter,
    SavedFilter,
  ];
  const lists = filterLists({
    loaded: true,
    failed: false,
    filters: [door, mine, all, detections, SYSTEM],
    others: [],
    places: [
      { filterId: door.id, position: 2, pinned: false, hidden: false },
      { filterId: mine.id, position: 3, pinned: true, hidden: false },
    ],
  });
  expect(lists.builtIns.map((filter) => filter.name)).toEqual(['All events', 'Detections']);
  // All events and Detections are listed like any filter: unplaced, they come first.
  expect(lists.shown.map((filter) => filter.name)).toEqual([
    'My cars',
    'All events',
    'Detections',
    'Front door people',
  ]);
  expect(lists.system.map((filter) => filter.name)).toEqual(['Camera offline']);
  const hidden = filterLists({
    loaded: true,
    failed: false,
    filters: [door, mine],
    others: [],
    places: [{ filterId: door.id, position: 0, pinned: false, hidden: true }],
  });
  expect(hidden.hidden.map((filter) => filter.name)).toEqual(['Front door people']);
  expect(hidden.shown.map((filter) => filter.name)).toEqual([
    'All events',
    'Detections',
    'My cars',
  ]);
});

test('the built-ins are offered even when the filters cannot be read', () => {
  const lists = filterLists({ loaded: true, failed: true, filters: [], others: [], places: [] });
  expect(lists.builtIns.map((filter) => filter.builtIn)).toEqual(['all_events', 'detections']);
});

test('pin, move and hide send every place, built-ins first, as the route replaces them', async () => {
  const box = fakeFeedBox();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={box.api}>{children}</ApiContext>
  );
  const { result } = renderHook(() => useFilters(), { wrapper });
  await waitFor(() => {
    expect(result.current.loaded).toBe(true);
  });
  await act(() => result.current.place(placesWith(result.current, 'mine', { move: -1 })));
  const sent = () =>
    box.asked.filter((one) => one.method === 'PUT' && one.path === 'filters/places').at(-1)
      ?.body as { places: { filterId: string; pinned: boolean; hidden: boolean }[] };
  expect(sent().places.map((one) => one.filterId)).toEqual([
    FAKE_FILTERS[0]?.id,
    FAKE_FILTERS[1]?.id,
    'mine',
    'rule-door',
  ]);
  expect(result.current.lists.shown.map((filter) => filter.id).slice(2)).toEqual([
    'mine',
    'rule-door',
  ]);

  await act(() => result.current.place(placesWith(result.current, 'rule-door', { pinned: true })));
  expect(result.current.lists.shown.map((filter) => filter.id)[0]).toBe('rule-door');
  await act(() => result.current.place(placesWith(result.current, 'mine', { hidden: true })));
  expect(sent().places.find((one) => one.filterId === 'mine')).toEqual({
    filterId: 'mine',
    pinned: false,
    hidden: true,
  });
  expect(result.current.lists.hidden.map((filter) => filter.id)).toEqual(['mine']);
});

test('screens that list the filters share one reading', async () => {
  const box = fakeFeedBox();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={box.api}>{children}</ApiContext>
  );
  const first = renderHook(() => useFilters(), { wrapper });
  const second = renderHook(() => useFilters(), { wrapper });
  await waitFor(() => {
    expect(second.result.current.loaded).toBe(true);
  });
  expect(first.result.current.lists.shown).toHaveLength(4);
  expect(box.asked.filter((one) => one.path === 'filters')).toHaveLength(1);
});

test('place writes go one at a time and in order, and a reading in flight never brings old places back', async () => {
  const box = fakeFeedBox();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={box.api}>{children}</ApiContext>
  );
  const { result } = renderHook(() => useFilters(), { wrapper });
  await waitFor(() => {
    expect(result.current.loaded).toBe(true);
  });
  await act(async () => {
    const reading = result.current.reload();
    const first = result.current.place(placesWith(result.current, 'mine', { pinned: true }));
    const second = result.current.place(placesWith(result.current, 'rule-door', { hidden: true }));
    await Promise.all([reading, first, second]);
  });
  const puts = box.asked.filter((one) => one.method === 'PUT' && one.path === 'filters/places');
  expect(puts).toHaveLength(2);
  expect(result.current.lists.hidden.map((filter) => filter.id)).toEqual(['rule-door']);
  // The last write is the order kept: the second was asked from the same list, so mine is unpinned again.
  expect(
    puts.map((one) =>
      (one.body as { places: { hidden: boolean }[] }).places.some((place) => place.hidden),
    ),
  ).toEqual([false, true]);
});

test('a module switched on or off reads the list again: its filters come and go with it', async () => {
  const box = fakeFeedBox();
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={box.api}>{children}</ApiContext>
  );
  const { result, unmount } = renderHook(() => useFilters(), { wrapper });
  await waitFor(() => {
    expect(result.current.loaded).toBe(true);
  });
  const readings = () => box.asked.filter((one) => one.path === 'filters').length;
  act(() => {
    window.dispatchEvent(new Event(MODULES_CHANGED));
  });
  await waitFor(() => {
    expect(readings()).toBe(2);
  });
  unmount();
  window.dispatchEvent(new Event(MODULES_CHANGED));
  expect(readings()).toBe(2);
});
