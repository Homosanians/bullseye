import { render, screen, within } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { FilterCondition, SavedFilter } from '../../api/types';
import { checksMode, ModeFiltersCard } from './ModeFiltersCard';

function filter(id: string, name: string, all: FilterCondition[]): SavedFilter {
  return {
    id,
    name,
    visibility: 'public',
    builtIn: null,
    ownerUserId: null,
    createdBy: 'you',
    conditions: { version: 1, all },
    revision: 1,
    created: '2026-11-23T00:00:00Z',
    updated: '2026-11-23T00:00:00Z',
    hiddenCameras: 0,
  };
}

function show(filters: SavedFilter[], others: SavedFilter[] = []) {
  const api = {
    listFilters: vi.fn(() => Promise.resolve({ filters, others })),
    getFilterPlaces: vi.fn(() => Promise.resolve([])),
  } as unknown as ApiClient;
  render(
    <ApiContext value={api}>
      <ModeFiltersCard />
    </ApiContext>,
  );
}

test('lists the filters with a Mode condition as links to their editor, one in an OR group too, never other users’ private ones', async () => {
  show(
    [
      filter('any-person', 'Any person', [{ kind: 'mode', include: ['away'] }]),
      filter('gate', 'Gate', [{ kind: 'camera', include: ['gate'], leaveOut: [] }]),
      filter('night', 'Perimeter at night', [
        { kind: 'any_of', groups: [[{ kind: 'mode', include: ['home'] }]] },
      ]),
    ],
    [filter('usera', 'Usera’s porch', [{ kind: 'mode', include: ['home', 'away'] }])],
  );
  await screen.findByRole('link', { name: 'Any person' });
  const links = screen.getByRole('group', { name: 'Filters that check the mode' });
  expect(
    within(links)
      .getAllByRole('link')
      .map((link) => link.textContent),
  ).toEqual(['Any person', 'Perimeter at night']);
  expect(within(links).getByRole('link', { name: 'Any person' })).toHaveAttribute(
    'href',
    expect.stringContaining('filter') as string,
  );
});

test('none yet: an empty state says where a mode is ticked', async () => {
  show([filter('gate', 'Gate', [{ kind: 'camera', include: ['gate'], leaveOut: [] }])]);
  expect(await screen.findByText(/No filter checks the mode yet/)).toBeInTheDocument();
  expect(screen.queryByRole('link')).toBeNull();
});

test('checksMode looks inside OR groups', () => {
  expect(
    checksMode([{ kind: 'any_of', groups: [[], [{ kind: 'mode', include: ['away'] }]] }]),
  ).toBe(true);
  expect(checksMode([{ kind: 'time', days: [] }])).toBe(false);
});
