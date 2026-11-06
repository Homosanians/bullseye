import { act, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { Fetch } from '../../api/client';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { MeContext } from '../../api/permissions';
import type { Me } from '../../api/types';
import { FAKE_ALL, FAKE_NOW, fakeFeedBox } from '../../feed/feedFakeBox';
import { hitOfRow } from '../search/useEventSearch';
import { chooseOption } from '../../test/chooseOption';
import { stubViewportWidth } from '../../test/viewport';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { AREAS, type Area } from '../areas';
import { Events } from './Events';
import { useSelection } from './useSelection';

vi.setConfig({ testTimeout: 20_000 });

vi.mock('../search/searchZone', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../search/searchZone')>()),
  searchZone: () => 'UTC',
}));

const area = AREAS.find((candidate) => candidate.id === 'events') as Area;
const ME = {
  id: 'u1',
  name: 'u1',
  email: null,
  isAdmin: false,
  permissions: ['live', 'playback'],
  mustChangePassword: false,
} as unknown as Me;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(FAKE_NOW);
  window.localStorage.clear();
  window.location.hash = '#/events';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

/** The feed's fake box, with the events search answering every event as results. */
function renderEvents(path: string, width?: number) {
  if (width !== undefined) stubViewportWidth(width);
  const box = fakeFeedBox();
  const searched: URL[] = [];
  const fetch: Fetch = (input, init) => {
    const url = new URL(input, 'https://box.example');
    if (url.pathname.endsWith('/search/events')) {
      searched.push(url);
      return Promise.resolve(
        Response.json({
          items: FAKE_ALL.map((row) => ({ ...hitOfRow(row), feedRow: undefined })),
          total: { count: FAKE_ALL.length, more: false },
        }),
      );
    }
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  const view = render(
    <ApiContext value={api}>
      <MeContext value={ME}>
        <LiveSocketContext value={fakeSockets().create}>
          <Events area={area} path={path} />
        </LiveSocketContext>
      </MeContext>
    </ApiContext>,
  );
  return { ...view, box, searched, user: userEvent.setup() };
}

const columns = () => document.querySelector<HTMLElement>('[data-layout]');
const current = () => document.querySelector<HTMLElement>('li[aria-current="true"]');

test('a wide screen has three columns: the lists and conditions, the results, the player', async () => {
  renderEvents('?show=detections', 1600);
  await screen.findByText(/results?$/);
  expect(columns()).toHaveAttribute('data-layout', 'wide');
  const lists = screen.getByRole('navigation', { name: 'Lists' });
  expect(
    within(lists)
      .getAllByRole('button')
      .map((button) => button.textContent),
  ).toEqual(['Alerts', 'Detections', 'All events']);
  expect(within(lists).getByRole('button', { name: 'Detections' })).toHaveAttribute(
    'aria-current',
    'true',
  );
  expect(screen.getByRole('region', { name: 'Event filters' })).toBeInTheDocument();
  expect(screen.getByRole('complementary', { name: 'Player' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Filters/ })).toBeNull();
});

test('a mid width has the results and the player, the lists and conditions behind Filters', async () => {
  renderEvents('?show=detections', 768);
  await screen.findByText(/results?$/);
  expect(columns()).toHaveAttribute('data-layout', 'mid');
  expect(screen.queryByRole('navigation', { name: 'Lists' })).toBeNull();
  expect(screen.getByRole('combobox', { name: 'Show' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /^Filters/ })).toBeInTheDocument();
  expect(screen.getByRole('complementary', { name: 'Player' })).toBeInTheDocument();
});

test('a phone has the results alone, the lists as chips, and a result opens the player', async () => {
  const { user } = renderEvents('?show=detections', 375);
  await screen.findByText(/results?$/);
  expect(columns()).toHaveAttribute('data-layout', 'narrow');
  expect(screen.queryByRole('complementary', { name: 'Player' })).toBeNull();
  expect(screen.getByRole('group', { name: 'Show' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /^Filters/ })).toBeInTheDocument();
  // Nothing is selected on a phone until a result is opened.
  expect(current()).toBeNull();
  const first = document.querySelector<HTMLElement>('li[data-event-id] button');
  if (first === null) throw new Error('no result');
  await user.click(first);
  expect(await screen.findByRole('dialog')).toBeInTheDocument();
});

test('a list as it is reads the feed, a condition makes it a search, and another list keeps the conditions', async () => {
  const { box, searched, user } = renderEvents('?show=all', 1600);
  await screen.findByText(/results?$/);
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  expect(searched).toHaveLength(0);
  await chooseOption('Time', 'Last 7 days', user);
  await waitFor(() => {
    expect(searched.length).toBeGreaterThan(0);
  });
  expect(searched.at(-1)?.searchParams.get('from')).toBe(
    new Date(FAKE_NOW - 7 * 86_400_000).toISOString(),
  );
  expect(window.location.hash).toBe('#/events?show=all&range=7d');
  // All events cannot hold a view yet: Save as view is there, off, and says why.
  await user.click(screen.getByRole('button', { name: 'View' }));
  const menu = await screen.findByRole('menu', { name: 'View' });
  expect(within(menu).getByRole('menuitem', { name: 'Save as view' })).toHaveAttribute(
    'aria-disabled',
    'true',
  );
  expect(
    within(menu).getByText('Saving a search on this list comes with saved filters'),
  ).toBeInTheDocument();
  await user.keyboard('{Escape}');

  // Another list keeps the conditions: the list is the base, the search is over it (E-R3).
  await user.click(
    within(screen.getByRole('navigation', { name: 'Lists' })).getByRole('button', {
      name: 'Detections',
    }),
  );
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections&range=7d');
  });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
  expect(box.feedAsks().at(-1)?.query.get('from')).toBe(
    new Date(FAKE_NOW - 7 * 86_400_000).toISOString(),
  );
  // On Detections it can be saved.
  await user.click(screen.getByRole('button', { name: 'View' }));
  expect(
    within(await screen.findByRole('menu', { name: 'View' })).getByRole('menuitem', {
      name: 'Save as view',
    }),
  ).not.toHaveAttribute('aria-disabled');
  await user.keyboard('{Escape}');

  // Any time again: the list as it is.
  await chooseOption('Time', 'Any time', user);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections');
  });
  expect(box.feedAsks().at(-1)?.query.get('from')).toBeNull();
});

test('alerts keep the urgent first, the first is selected and plays, and up and down move it', async () => {
  const { user } = renderEvents('?show=alerts', 1600);
  await screen.findByText(/results?$/);
  // The urgent alert heads the list though it is older, and is selected on open.
  await waitFor(() => {
    expect(current()).toHaveAttribute('data-event-id', 'a-urgent');
  });
  const pane = screen.getByRole('complementary', { name: 'Player' });
  expect(within(pane).getByRole('region', { name: 'gate' })).toBeInTheDocument();
  expect(within(pane).getByText('Urgent · Front door people')).toBeInTheDocument();
  await user.keyboard('{ArrowDown}');
  expect(current()).toHaveAttribute('data-event-id', 'a-normal');
  expect(within(pane).getByText('Gate vehicles')).toBeInTheDocument();
  await user.keyboard('{ArrowDown}');
  expect(current()).toHaveAttribute('data-event-id', 'a-normal');
  await user.keyboard('{ArrowUp}');
  expect(current()).toHaveAttribute('data-event-id', 'a-urgent');
  // A click selects too, and the address does not change.
  const normal = document.querySelector<HTMLElement>('li[data-event-id="a-normal"] button');
  if (normal === null) throw new Error('no row');
  await user.click(normal);
  expect(current()).toHaveAttribute('data-event-id', 'a-normal');
  expect(window.location.hash).toBe('#/events?show=alerts');
});

test('the selection stays on its result when new ones come in, and goes to the first when it goes', () => {
  const { result, rerender } = renderHook(
    ({ ids, key }: { ids: string[]; key: string }) => useSelection(ids, key, true),
    { initialProps: { ids: ['b', 'c'], key: 'k' } },
  );
  expect(result.current.selectedId).toBe('b');
  act(() => {
    result.current.select('c');
  });
  rerender({ ids: ['a', 'b', 'c'], key: 'k' });
  expect(result.current.selectedId).toBe('c');
  rerender({ ids: ['a', 'b'], key: 'k' });
  expect(result.current.selectedId).toBe('a');
  // Another list or search starts on its first.
  act(() => {
    result.current.select('b');
  });
  rerender({ ids: ['x', 'y'], key: 'other' });
  expect(result.current.selectedId).toBe('x');
});

test('up and down are not taken from a field or a slider', () => {
  const { result } = renderHook(() => useSelection(['a', 'b'], 'k', true));
  const input = document.createElement('input');
  document.body.append(input);
  input.focus();
  act(() => {
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
  });
  expect(result.current.selectedId).toBe('a');
  input.remove();
  act(() => {
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown' }));
  });
  expect(result.current.selectedId).toBe('b');
});
