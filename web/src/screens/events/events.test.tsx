import { act, cleanup, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { Fetch } from '../../api/client';
import { createApiClient } from '../../api/client';
import { createMockControlPlane } from '../../api/mock';
import { ApiContext } from '../../api/context';
import { MeContext } from '../../api/permissions';
import type { EventHit, Me } from '../../api/types';
import { FAKE_ALL, FAKE_DETECTIONS, FAKE_NOW, fakeFeedBox } from '../../feed/feedFakeBox';
import { hitOfRow } from '../search/useEventSearch';
import { stubViewportWidth } from '../../test/viewport';
import { chooseTime } from '../../test/chooseTime';
import { LiveSocketContext } from '../../video/context';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { fakeSockets } from '../../video/fakes';
import { MODULES_CHANGED } from '../../modules/useModules';
import { AREAS, type Area } from '../areas';
import { Events } from './Events';
import { eventHref } from './eventsAddress';
import { useSelection } from './useSelection';
import { cssClass } from '../../test/cssClass';
import filterStyles from '../../filters/filters.module.css';
import eventsStyles from './events.module.css';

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

/** A live-only user: may watch live, may not play recordings. */
const LIVE_ONLY = { ...ME, permissions: ['live'] } as unknown as Me;

/** The box that lists the cameras (Gate among them). */
const DEVICES_BOX = createMockControlPlane(FAKE_NOW);

interface RenderOptions {
  width?: number;
  me?: Me;
  /** Holds the answer of the events search number `n` (counted from 1) until it settles. */
  holdSearch?: (n: number) => Promise<void> | null;
  /** The camera's pre-roll and post-roll the feed's rows carry, as a box that sends them. */
  rolls?: { preRollMs: number; postRollMs: number };
  /** The events the box answers by id (`GET search/events/{id}`); any other is not kept (404). */
  kept?: Record<string, EventHit>;
}

/** The feed's fake box, with the events search answering every event as results (ids `<n>-<row>`). */
function renderEvents(path: string, widthOrOptions?: number | RenderOptions) {
  const options: RenderOptions =
    typeof widthOrOptions === 'number' ? { width: widthOrOptions } : (widthOrOptions ?? {});
  if (options.width !== undefined) stubViewportWidth(options.width);
  const box = fakeFeedBox();
  const searched: URL[] = [];
  const asked: string[] = [];
  const coverage: URL[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'https://box.example');
    asked.push(url.pathname);
    if (url.pathname.endsWith('/coverage')) coverage.push(url);
    const rolls = options.rolls;
    if (rolls !== undefined && url.pathname.endsWith('/feed')) {
      const page = (await (await box.fetch(input, init)).json()) as { items: object[] };
      return Response.json({ ...page, items: page.items.map((row) => ({ ...row, ...rolls })) });
    }
    const one = /\/search\/events\/([^/]+)$/.exec(url.pathname);
    if (one !== null) {
      const id = decodeURIComponent(one[1] ?? '');
      const hit = options.kept?.[id];
      return hit === undefined
        ? Response.json(
            { title: 'The event was not found', status: 404 },
            { status: 404, headers: { 'Content-Type': 'application/problem+json' } },
          )
        : Response.json(hit);
    }
    if (url.pathname.endsWith('/search/events')) {
      searched.push(url);
      const n = searched.length;
      await options.holdSearch?.(n);
      return Response.json({
        items: FAKE_ALL.map((row) => ({
          ...hitOfRow(row),
          event: { ...hitOfRow(row).event, id: `${String(n)}-${row.id}` },
          feedRow: undefined,
        })),
        total: { count: FAKE_ALL.length, more: false },
      });
    }
    if (url.pathname.endsWith('/devices')) return DEVICES_BOX.fetch(input, init);
    return box.fetch(input, init);
  };
  const api = createApiClient({ fetch });
  const sockets = fakeSockets().create;
  const page = () => (
    <ApiContext value={api}>
      <MeContext value={options.me ?? ME}>
        <LiveSocketContext value={sockets}>
          <Events area={area} path={path} />
        </LiveSocketContext>
      </MeContext>
    </ApiContext>
  );
  const view = render(page());
  /** The window takes another width, as a tablet that is turned. */
  const turn = (width: number) => {
    stubViewportWidth(width);
    view.rerender(page());
  };
  return { ...view, turn, box, searched, asked, coverage, user: userEvent.setup() };
}

const columns = () => document.querySelector<HTMLElement>('[data-layout]');
const filtersNav = () => screen.getByRole('navigation', { name: 'Filters' });
/** The left column's filters by their names (not their place menus, nor the editor's buttons). */
const filterNames = () =>
  [
    ...filtersNav().querySelectorAll(
      `button.${cssClass(filterStyles, 'filtersListButton')} .${cssClass(filterStyles, 'filtersListName')}`,
    ),
  ].map((button) => button.textContent);
/** A dialog's title, by what it is labelled with. */
const titleOf = (dialog: HTMLElement) =>
  document.getElementById(dialog.getAttribute('aria-labelledby') ?? '')?.textContent ?? '';
const current = () => document.querySelector<HTMLElement>('li[aria-current="true"]');
const rowButton = (id: string) =>
  document.querySelector<HTMLElement>(`li[data-event-id="${id}"] button`);

test('a wide screen has three columns: the filters and the editor, the results, the player', async () => {
  renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  expect(columns()).toHaveAttribute('data-layout', 'wide');
  // One grouping of saved filters: System, then Mine, then Shared; no Alerts.
  await waitFor(() => {
    expect(filterNames()).toEqual(['All events', 'Detections', 'My cars', 'Front door people']);
  });
  expect(within(filtersNav()).getByRole('button', { name: 'Detections' })).toHaveAttribute(
    'aria-current',
    'true',
  );
  // On a wide screen the filter is edited in the middle column, in place of the results; the
  // left column keeps the list, the edited row marked.
  expect(screen.queryByRole('region', { name: 'Detections: conditions' })).toBeNull();
  // One line a row: no text lines under it; a pencil edits, and marks the row being edited.
  expect(within(filtersNav()).queryByText('Hide the conditions')).toBeNull();
  await userEvent.click(within(filtersNav()).getByRole('button', { name: 'Edit Detections' }));
  const editor = screen.getByRole('region', { name: 'Detections: conditions' });
  expect(within(filtersNav()).queryByRole('region', { name: 'Detections: conditions' })).toBeNull();
  expect(editor.closest(`.${cssClass(eventsStyles, 'eventsResults')}`)).not.toBeNull();
  expect(editor).toHaveAttribute('data-wide');
  expect(screen.queryByText(/^[\d,]+\+? results?$/)).toBeNull();
  expect(within(filtersNav()).getByRole('button', { name: 'Edit Detections' })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  expect(within(filtersNav()).queryByText('Editing')).toBeNull();
  // While editing, the search's own conditions are put away (one camera list on screen); the list
  // ends with + New filter.
  expect(screen.queryByRole('button', { name: /^Time:/ })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Search' })).toBeNull();
  expect(within(filtersNav()).getByRole('button', { name: 'New filter' })).toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Back to the results' }));
  expect(await screen.findByText('Results')).toBeInTheDocument();
  expect(screen.getByRole('region', { name: 'Event filters' })).toBeInTheDocument();
  expect(screen.getByRole('complementary', { name: 'Player' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Filters/ })).toBeNull();
});

test('a mid width has the results and the player, the lists as All | Detections and a menu, its conditions in the menu', async () => {
  renderEvents('?show=detections', 768);
  await screen.findByText('Results');
  expect(columns()).toHaveAttribute('data-layout', 'mid');
  expect(screen.queryByRole('navigation', { name: 'Filters' })).toBeNull();
  // Option A at a mid width too: All | Detections and the saved filters' menu, one filter control.
  expect(screen.getByRole('radiogroup', { name: 'Show' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /^Saved filter/ })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Filters/ })).toBeNull();
  expect(screen.getByRole('complementary', { name: 'Player' })).toBeInTheDocument();
});

test('a phone has the results alone, the lists as All | Detections and a menu, and a result opens the player', async () => {
  const { user } = renderEvents('?show=detections', 375);
  await screen.findByText('Results');
  expect(columns()).toHaveAttribute('data-layout', 'narrow');
  expect(screen.queryByRole('complementary', { name: 'Player' })).toBeNull();
  expect(screen.getByRole('radiogroup', { name: 'Show' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /^Saved filter/ })).toBeInTheDocument();
  // One filter control on a phone: the conditions are the saved filters' menu's last row.
  expect(screen.queryByRole('button', { name: /^Filters/ })).toBeNull();
  // Nothing is selected on a phone until a result is opened.
  expect(current()).toBeNull();
  const first = document.querySelector<HTMLElement>('li[data-event-id] button');
  if (first === null) throw new Error('no result');
  await user.click(first);
  expect(await screen.findByRole('dialog')).toBeInTheDocument();
});

test('a list as it is reads the feed, a condition makes it a search, and another list keeps the conditions', async () => {
  const { box, searched, user } = renderEvents('?show=all', 1600);
  await screen.findByText('Results');
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  expect(searched).toHaveLength(0);
  await chooseTime('Last 7 days', user);
  await waitFor(() => {
    expect(searched.length).toBeGreaterThan(0);
  });
  expect(searched.at(-1)?.searchParams.get('from')).toBe(
    new Date(FAKE_NOW - 7 * 86_400_000).toISOString(),
  );
  expect(window.location.hash).toBe('#/events?show=all&range=7d');
  // Save as view is retired: a search is saved as a filter (the editor's Save as filter).
  expect(screen.queryByRole('button', { name: 'View' })).toBeNull();

  // Another list keeps the conditions: the list is the base, the search is over it.
  await user.click(within(filtersNav()).getByRole('button', { name: 'Detections' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections&range=7d');
  });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
  expect(box.feedAsks().at(-1)?.query.get('from')).toBe(
    new Date(FAKE_NOW - 7 * 86_400_000).toISOString(),
  );

  // Any time again: the list as it is.
  await chooseTime('Any time', user);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections');
  });
  expect(box.feedAsks().at(-1)?.query.get('from')).toBeNull();
});

test('the newest is selected and plays, and up and down move it', async () => {
  const { user } = renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(current()).toHaveAttribute('data-event-id', 'd-person');
  });
  const pane = screen.getByRole('complementary', { name: 'Player' });
  expect(within(pane).getByRole('region', { name: 'Gate' })).toBeInTheDocument();
  // Focus elsewhere: the arrows are the page's (they scroll it), not the list's.
  await user.keyboard('{ArrowDown}');
  expect(current()).toHaveAttribute('data-event-id', 'd-person');
  // In the results the arrows move the selection, and the focus goes with it.
  rowButton('d-person')?.focus();
  await user.keyboard('{ArrowDown}');
  expect(rowButton('d-car')).toHaveFocus();
  expect(current()).toHaveAttribute('data-event-id', 'd-car');
  await user.keyboard('{ArrowDown}');
  expect(current()).toHaveAttribute('data-event-id', 'd-car');
  await user.keyboard('{ArrowUp}');
  expect(current()).toHaveAttribute('data-event-id', 'd-person');
  // A click selects too, and the address does not change.
  const car = document.querySelector<HTMLElement>('li[data-event-id="d-car"] button');
  if (car === null) throw new Error('no row');
  await user.click(car);
  expect(current()).toHaveAttribute('data-event-id', 'd-car');
  expect(window.location.hash).toBe('#/events?show=detections');
});

test("the pane plays a newer event in its camera's whole window, from the lead-in before it", async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  // The page is opened before the newest detection (d-person, 3 min ago) began.
  vi.setSystemTime(FAKE_NOW - 7 * 60_000);
  const { user, coverage } = renderEvents('?show=detections', {
    width: 1600,
    rolls: { preRollMs: 8000, postRollMs: 20_000 },
  });
  await screen.findByText('Results');
  const go = async (id: string) => {
    const row = rowButton(id);
    if (row === null) throw new Error('no row');
    await user.click(row);
    expect(current()).toHaveAttribute('data-event-id', id);
  };
  await go('d-car');
  // Later, with the same pane, the newer one is chosen.
  vi.setSystemTime(FAKE_NOW);
  seek.mockClear();
  const asked = coverage.length;
  await go('d-person');
  const person = FAKE_DETECTIONS[0];
  if (person?.end == null) throw new Error('no detection');
  const start = Date.parse(person.start);
  const end = Date.parse(person.end);
  await waitFor(() => {
    expect(coverage.length).toBeGreaterThan(asked);
  });
  const window = coverage.at(-1);
  expect([window?.searchParams.get('from'), window?.searchParams.get('to')]).toEqual([
    new Date(start - 8000).toISOString(),
    new Date(end + 20_000).toISOString(),
  ]);
  // Playback begins the lead-in (2 s, the built-in) before the event, not at the window's start.
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(start - 2000);
  });
  seek.mockRestore();
  stop.mockRestore();
});

test('a saved filter reads the feed under it, and its search passes it too', async () => {
  const { box, searched, user } = renderEvents('?filter=rule-door', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('filter')).toBe('rule-door');
  });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  expect(screen.getByRole('heading', { name: 'Front door people' })).toBeInTheDocument();
  await chooseTime('Last 7 days', user);
  await waitFor(() => {
    expect(searched.at(-1)?.searchParams.get('filter')).toBe('rule-door');
  });
  expect(window.location.hash).toBe('#/events?filter=rule-door&range=7d');
});

test('an old view or rule address opens its filter; Alerts is Detections', async () => {
  renderEvents('?view=mine', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?filter=mine');
  });
  cleanup();
  renderEvents('rules/rule-door', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?filter=rule-door');
  });
  cleanup();
  renderEvents('?show=alerts', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=detections');
  });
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

test('up and down belong to the results region alone, and not to a field in it', () => {
  const region = document.createElement('div');
  const input = document.createElement('input');
  const row = document.createElement('button');
  region.append(input, row);
  document.body.append(region);
  const { result } = renderHook(() => useSelection(['a', 'b'], 'k', true, { current: region }));
  const press = (target: EventTarget) => {
    act(() => {
      target.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    });
  };
  press(window);
  press(document.body);
  expect(result.current.selectedId).toBe('a');
  press(input);
  expect(result.current.selectedId).toBe('a');
  press(row);
  expect(result.current.selectedId).toBe('b');
  region.remove();
});

test('a live-only user gets no player: the details and the way to live, and no recording asked', async () => {
  const { asked } = renderEvents('?show=detections', { width: 1600, me: LIVE_ONLY });
  await screen.findByText('Results');
  const pane = screen.getByRole('complementary', { name: 'Player' });
  expect(await within(pane).findByText('Live view only for this camera.')).toBeInTheDocument();
  expect(within(pane).getByRole('link', { name: 'Go to live' })).toHaveAttribute(
    'href',
    '#/live/gate',
  );
  expect(within(pane).getByText('When')).toBeInTheDocument();
  expect(pane.querySelector('video')).toBeNull();
  expect(asked.some((path) => /coverage|recordings|clip/.test(path))).toBe(false);
});

test('opening an address does not change the list remembered; a list picked does', async () => {
  const { user } = renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  expect(window.localStorage.getItem('bullseye.feedChoice.u1')).toBeNull();
  await user.click(within(filtersNav()).getByRole('button', { name: 'All events' }));
  expect(window.localStorage.getItem('bullseye.feedChoice.u1')).toBe('all');
});

test('detections keep to the user cameras, and all events takes in the server', async () => {
  const { box, user } = renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.getAll('camera')).toContain('gate');
  });
  await user.click(within(filtersNav()).getByRole('button', { name: 'All events' }));
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  });
  expect(box.feedAsks().at(-1)?.query.getAll('camera')).toEqual([]);
});

test('a search after the feed starts fresh, and nothing is selected while results are stale', async () => {
  let release: () => void = () => undefined;
  const held = new Promise<void>((resolve) => {
    release = resolve;
  });
  let release3: () => void = () => undefined;
  const held3 = new Promise<void>((resolve) => {
    release3 = resolve;
  });
  const { user } = renderEvents('?show=all', {
    width: 1600,
    holdSearch: (n) => (n === 2 ? held : n === 3 ? held3 : null),
  });
  await screen.findByText('Results');
  // A search, its first answer.
  await chooseTime('Last 7 days', user);
  await waitFor(() => {
    expect(document.querySelector('li[data-event-id^="1-"]')).not.toBeNull();
  });
  // Another condition: the last results stay dimmed, and none of them is selected meanwhile.
  await chooseTime('Last 30 days', user);
  await waitFor(() => {
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull();
  });
  expect(current()).toBeNull();
  release();
  await waitFor(() => {
    expect(current()?.dataset.eventId?.startsWith('2-')).toBe(true);
  });

  // Back to the list as it is, then a search again: the old search never comes back.
  await chooseTime('Any time', user);
  await waitFor(() => {
    expect(document.querySelector('li[data-event-id^="2-"]')).toBeNull();
  });
  await chooseTime('Last hour', user);
  expect(document.querySelector('li[data-event-id^="2-"]')).toBeNull();
  expect(screen.getByRole('group', { name: 'Results' })).toHaveAttribute('aria-busy', 'true');
  release3();
  await waitFor(() => {
    expect(document.querySelector('li[data-event-id^="3-"]')).not.toBeNull();
  });
});

test('a row is one line: a bell when it notifies me, the name, its count; no badges, pin or hide at rest', async () => {
  // Kept uncluttered: the icon, the name, the count; nothing else.
  renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  const door = await waitFor(() => {
    const row = within(filtersNav())
      .getByRole('button', { name: /^Front door people/ })
      .closest('li');
    if (!row) throw new Error('no row');
    expect(row).toHaveTextContent('46');
    return row;
  });
  expect(within(door).getByTitle('Notifies you')).toBeInTheDocument();
  expect(within(door).queryByText('Critical')).toBeNull();
  expect(within(door).getByTitle('Front door people')).toBeInTheDocument();
  const mine = within(filtersNav())
    .getByRole('button', { name: /^My cars/ })
    .closest('li');
  expect(mine?.querySelector('[title="Notifies you"]')).toBeNull();
  // No pin, hide or grip until Edit list; a hairline between the groups (System, Mine, Shared).
  expect(
    within(filtersNav()).queryByRole('button', { name: /^(Pin|Unpin|Hide|Move) / }),
  ).toBeNull();
  expect(within(filtersNav()).getAllByRole('separator')).toHaveLength(2);
});

test('Edit list: grips, pin and hide on every row, hidden ones greyed, All events and Detections stay put, Done closes it', async () => {
  const { user } = renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  await user.click(await screen.findByRole('button', { name: 'Edit list' }));
  const nav = filtersNav();
  expect(within(nav).getByRole('button', { name: 'Move My cars' })).toBeInTheDocument();
  expect(within(nav).getByRole('button', { name: 'Pin My cars to the top' })).toBeInTheDocument();
  expect(within(nav).queryByRole('button', { name: 'Move All events' })).toBeNull();
  expect(within(nav).queryByRole('button', { name: 'Move Detections' })).toBeNull();
  await user.click(within(nav).getByRole('button', { name: 'Hide My cars from my lists' }));
  // Hidden, it stays in the list while editing it: greyed, with its eye to show it again.
  const shown = await within(nav).findByRole('button', { name: 'Show My cars in my lists' });
  expect(shown.closest('[data-hidden]')).not.toBeNull();
  await user.click(screen.getByRole('button', { name: 'Done' }));
  expect(within(filtersNav()).queryByRole('button', { name: /^Move / })).toBeNull();
  await waitFor(() => {
    expect(filterNames()).not.toContain('My cars');
  });
});

test('+ New filter opens an editor for a draft; back to the results leaves nothing saved', async () => {
  const { user, box } = renderEvents('?show=detections', 1600);
  await screen.findByText('Results');
  await user.click(await within(filtersNav()).findByRole('button', { name: 'New filter' }));
  expect(await screen.findByRole('region', { name: 'New filter: conditions' })).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Back to the results' }));
  expect(await screen.findByText('Results')).toBeInTheDocument();
  expect(box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(false);
  expect(filterNames()).not.toContain('New filter');
});

test('make a filter for this zone opens a new filter of the camera and zone, on a wide screen and a phone', async () => {
  const path = '?newFilterCamera=gate&newFilterZone=zone-gate&newFilterName=Gate';
  const wide = renderEvents(path, 1600);
  // Its editor, named after the zone, holds the camera and the zone; nothing is saved until Save.
  expect(await screen.findByRole('region', { name: 'Gate: conditions' })).toBeInTheDocument();
  expect(wide.box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(false);
  wide.unmount();

  renderEvents(path, 375);
  const dialog = await screen.findByRole('dialog', { name: 'New filter' });
  expect(
    await within(dialog).findByRole('region', { name: 'Gate: conditions' }),
  ).toBeInTheDocument();
});

test.each([1600, 375])(
  'New filter of a vehicle by name at %i px notifies me unless I turn it off, and nothing is made until Save',
  async (width) => {
    const path = '?newFilterFor=vehicle-van&newFilterName=Grey%20van';
    const { user, box } = renderEvents(path, width);
    const editor = await screen.findByRole('region', { name: 'Grey van: conditions' });
    expect(within(editor).getByRole('textbox', { name: 'Name' })).toHaveValue('Grey van');
    const notify = await within(editor).findByRole('switch', { name: 'Notify me' });
    expect(notify).toBeChecked();
    expect(
      box.asked.some(
        (one) => one.method === 'PUT' || `${one.method} ${one.path}` === 'POST filters',
      ),
    ).toBe(false);

    await user.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(
        box.asked.filter((one) => one.method === 'PUT' && one.path.endsWith('/subscription')),
      ).toHaveLength(1);
    });
    expect(
      box.asked.filter((one) => one.method === 'POST' && one.path === 'filters'),
    ).toMatchObject([
      {
        body: {
          name: 'Grey van',
          visibility: 'private',
          conditions: { all: [{ kind: 'identity_match', identities: ['vehicle-van'] }] },
        },
      },
    ]);
  },
);

test.each([1600, 900, 375])(
  'an address that asks for a filter to be changed opens its editor at %i px, once',
  async (width) => {
    renderEvents('?filter=rule-door&edit=1', width);
    expect(await screen.findByRole('region', { name: /: conditions$/ })).toBeInTheDocument();
    // The address is the list's own again, so that Back does not open the editor once more.
    await waitFor(() => {
      expect(window.location.hash).not.toContain('edit=');
    });
  },
);

test.each([1600, 900, 375])(
  'an address that asks for a filter that is gone says so at %i px, and opens no editor of another',
  async (width) => {
    renderEvents('?filter=no-such-filter&edit=1', width);
    expect(await screen.findByText('That filter is no longer listed')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /: conditions$/ })).toBeNull();
    expect(screen.queryByRole('dialog')).toBeNull();
    // Detections stands in for it, as before.
    await waitFor(() => {
      expect(window.location.hash).toContain('show=detections');
    });
  },
);

test('a filter remembered that is gone is Detections, with no word of it', async () => {
  window.localStorage.setItem(`bullseye.feedChoice.${ME.id}`, 'filter:no-such-filter');
  renderEvents('', 1600);
  await waitFor(() => {
    expect(current()).not.toBeNull();
  });
  expect(screen.queryByText('That filter is no longer listed')).toBeNull();
});

test('a tablet that is turned goes on with the filter being edited, and never opens one that was closed', async () => {
  const editor = () => screen.queryByRole('region', { name: 'Front door people: conditions' });
  const { user, turn } = renderEvents('?filter=rule-door&edit=1', 820);
  const dialog = await screen.findByRole('dialog', { name: 'Front door people' });
  // Turned while it is open: the same filter is edited in the middle column.
  turn(1180);
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(editor()).toBeInTheDocument();
  turn(820);
  expect(await screen.findByRole('dialog', { name: 'Front door people' })).toBeInTheDocument();
  expect(dialog).not.toBeInTheDocument();

  // Closed as a dialog, it stays closed in the column.
  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  turn(1180);
  expect(screen.queryByRole('button', { name: 'Back to the results' })).toBeNull();

  // Opened in the column and left there, it is no dialog after a turn.
  await user.click(screen.getByRole('button', { name: 'Edit Front door people' }));
  await user.click(await screen.findByRole('button', { name: 'Back to the results' }));
  turn(820);
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('a new filter begun while another is edited is the only one open after a turn', async () => {
  const { user, turn } = renderEvents('?filter=rule-door&edit=1', 1600);
  await screen.findByRole('button', { name: 'Back to the results' });
  await user.click(screen.getByRole('button', { name: 'New filter' }));
  turn(820);
  expect(
    screen
      .getAllByRole('dialog')
      .map((dialog) => dialog.getAttribute('aria-label') ?? titleOf(dialog)),
  ).toEqual(['New filter']);
  await user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});

test('choosing the filter that is being edited keeps its editor, another one closes it for good', async () => {
  const back = () => screen.queryByRole('button', { name: 'Back to the results' });
  const { user } = renderEvents('?filter=rule-door&edit=1', 1600);
  expect(await screen.findByRole('button', { name: 'Back to the results' })).toBeInTheDocument();
  const row = (name: string) =>
    within(filtersNav()).getByRole('button', { name: new RegExp(`^${name}`) });
  await user.click(row('Front door people'));
  expect(back()).toBeInTheDocument();
  await user.click(row('Detections'));
  expect(back()).toBeNull();
  await user.click(row('Front door people'));
  expect(back()).toBeNull();
});

const asksToLeave = () => screen.queryByRole('dialog', { name: 'Leave the filter?' });
const answerLeaving = async (user: ReturnType<typeof userEvent.setup>, name: string) => {
  const ask = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  expect(ask).toHaveTextContent('The changes to this filter are not saved.');
  await user.click(within(ask).getByRole('button', { name }));
};
const inEditor = (name: string) => screen.queryByRole('region', { name: `${name}: conditions` });
const renamed = async (user: ReturnType<typeof userEvent.setup>, editor: string) => {
  const region = await screen.findByRole('region', { name: `${editor}: conditions` });
  await user.type(within(region).getByRole('textbox', { name: 'Name' }), ' at night');
};
/** The dialog the editor of a phone stands in, by its title. */
const close = (title: string) =>
  within(screen.getByRole('dialog', { name: title })).getAllByRole('button', { name: 'Close' })[0];
const MINE_EDIT = '?filter=mine&edit=1';
type User = ReturnType<typeof userEvent.setup>;

test.each<[string, string, number, string, (user: User) => Promise<void>]>([
  [
    'Back to the results',
    MINE_EDIT,
    1600,
    'My cars',
    (user) => user.click(screen.getByRole('button', { name: 'Back to the results' })),
  ],
  [
    'Back to the results, a new filter',
    '?newFilter=notify',
    1600,
    'New filter',
    (user) => user.click(screen.getByRole('button', { name: 'Back to the results' })),
  ],
  ['the ×', MINE_EDIT, 375, 'My cars', (user) => user.click(close('My cars') as HTMLElement)],
  [
    'the × of a new filter',
    '?newFilter=notify',
    375,
    'New filter',
    (user) => user.click(close('New filter') as HTMLElement),
  ],
  ['Escape', '?newFilter=notify', 375, 'New filter', (user) => user.keyboard('{Escape}')],
  [
    'a press outside',
    '?newFilter=notify',
    820,
    'New filter',
    (user) => user.click(screen.getByTestId('scrim')),
  ],
])(
  '%s asks before a changed filter is closed, and Discard changes saves nothing',
  async (_, path, width, name, leave) => {
    const { user, box } = renderEvents(path, width);
    await renamed(user, name);
    await leave(user);
    await answerLeaving(user, 'Keep editing');
    expect(
      within(inEditor(name) as HTMLElement).getByRole('textbox', { name: 'Name' }),
    ).toHaveValue(`${name} at night`);

    await leave(user);
    await answerLeaving(user, 'Discard changes');
    await waitFor(() => {
      expect(inEditor(name)).toBeNull();
    });
    expect(asksToLeave()).toBeNull();
    expect(box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(false);
    expect(box.asked.some((one) => one.method === 'PUT' && /^filters\//.test(one.path))).toBe(
      false,
    );
  },
);

test.each([375, 1600])(
  'at %i px Save and continue on the way out saves the filter and closes it',
  async (width) => {
    const { user, box } = renderEvents('?newFilter=notify', width);
    await renamed(user, 'New filter');
    await user.click(
      width === 375
        ? (close('New filter') as HTMLElement)
        : screen.getByRole('button', { name: 'Back to the results' }),
    );
    await answerLeaving(user, 'Save and continue');
    await waitFor(() => {
      expect(inEditor('New filter')).toBeNull();
    });
    expect(asksToLeave()).toBeNull();
    expect(box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(true);
  },
);

test.each([
  ['the empty Notifications tab', '?newFilter=notify', 'New filter'],
  ['a vehicle', '?newFilterFor=vehicle-van&newFilterName=Grey%20van', 'Grey van'],
  ['a zone', '?newFilterCamera=gate&newFilterZone=zone-gate&newFilterName=Gate', 'Gate'],
])('a new filter from %s that nobody touched closes at once', async (_, path, name) => {
  const phone = renderEvents(path, 375);
  await screen.findByRole('region', { name: `${name}: conditions` });
  await within(inEditor(name) as HTMLElement).findByRole('switch', { name: 'Notify me' });
  await phone.user.keyboard('{Escape}');
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  phone.unmount();

  const wide = renderEvents(path, 1600);
  await screen.findByRole('region', { name: `${name}: conditions` });
  await wide.user.click(screen.getByRole('button', { name: 'Back to the results' }));
  expect(inEditor(name)).toBeNull();
  expect(asksToLeave()).toBeNull();
});

test('turning off Notify me of a new filter that starts with it on is a change', async () => {
  const { user } = renderEvents('?newFilter=notify', 375);
  const editor = await screen.findByRole('region', { name: 'New filter: conditions' });
  await user.click(await within(editor).findByRole('switch', { name: 'Notify me' }));
  await user.keyboard('{Escape}');
  await answerLeaving(user, 'Discard changes');
  await waitFor(() => {
    expect(inEditor('New filter')).toBeNull();
  });
});

test.each<[string, RegExp | string, string | null]>([
  ['another filter', /^Detections/, null],
  ['the pencil of another filter', 'Edit Front door people', 'Front door people'],
  ['New filter', 'New filter', 'New filter'],
  ['its own pencil', 'Edit My cars', null],
])(
  '%s in the column asks before it takes the place of a changed filter',
  async (_, button, next) => {
    const { user } = renderEvents(MINE_EDIT, 1600);
    await renamed(user, 'My cars');
    const press = () => user.click(within(filtersNav()).getByRole('button', { name: button }));
    await press();
    await answerLeaving(user, 'Keep editing');
    expect(inEditor('My cars')).toBeInTheDocument();
    await press();
    await answerLeaving(user, 'Discard changes');
    await waitFor(() => {
      expect(inEditor('My cars')).toBeNull();
    });
    if (next !== null)
      expect(
        await screen.findByRole('region', { name: `${next}: conditions` }),
      ).toBeInTheDocument();
  },
);

test.each(['Hide the conditions', 'Close', /^Show .*results?$/])(
  "in a tablet's Filters sheet, %s asks before a changed filter goes",
  async (button) => {
    const { user } = renderEvents('?filter=mine', 768);
    await screen.findByText('Results');
    await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
    await user.click(screen.getByRole('menuitem', { name: /^Edit conditions/ }));
    await renamed(user, 'My cars');
    const sheet = screen.getByRole('dialog', { name: 'Filters' });
    await user.click(within(sheet).getAllByRole('button', { name: button })[0] as HTMLElement);
    await answerLeaving(user, 'Discard changes');
    await waitFor(() => {
      expect(inEditor('My cars')).toBeNull();
    });
  },
);

const nameIn = (editor: string) =>
  within(inEditor(editor) as HTMLElement).getByRole('textbox', { name: 'Name' });

test.each<[string, string, string, readonly number[]]>([
  ['a filter in its dialog', MINE_EDIT, 'My cars', [820, 1180, 820]],
  ['a filter in the column', MINE_EDIT, 'My cars', [1180, 820, 1180]],
  ['a new filter', '?newFilter=notify', 'New filter', [820, 1180, 820]],
  ['a filter on a phone', MINE_EDIT, 'My cars', [375, 820, 375]],
])(
  '%s keeps what was changed in it when the screen is turned',
  async (_, path, name, [from, to, back]) => {
    const { user, turn, box } = renderEvents(path, from);
    await renamed(user, name);
    await user.click(within(inEditor(name) as HTMLElement).getByRole('button', { name: 'Person' }));
    expect(nameIn(name)).toHaveValue(`${name} at night`);
    for (const width of [to, back]) {
      turn(width as number);
      expect(nameIn(name)).toHaveValue(`${name} at night`);
      expect(
        within(inEditor(name) as HTMLElement).getByRole('button', {
          name: 'Person',
          pressed: true,
        }),
      ).toBeInTheDocument();
    }
    // Still a draft: it is asked about, and nothing was written.
    expect(box.asked.some((one) => one.method === 'PUT')).toBe(false);
  },
);

test('the field being typed in keeps the focus when the screen is turned', async () => {
  const { user, turn } = renderEvents(MINE_EDIT, 820);
  await renamed(user, 'My cars');
  turn(1180);
  expect(nameIn('My cars')).toHaveFocus();
  turn(820);
  expect(nameIn('My cars')).toHaveFocus();
  await user.keyboard(', later');
  expect(nameIn('My cars')).toHaveValue('My cars at night, later');
});

test.each([1180, 375])(
  "a filter changed in a tablet's Filters sheet goes on as the one being edited at %i px",
  async (width) => {
    const { user, turn } = renderEvents('?filter=mine', 768);
    await screen.findByText('Results');
    await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
    await user.click(screen.getByRole('menuitem', { name: /^Edit conditions/ }));
    await renamed(user, 'My cars');
    turn(width);
    expect(nameIn('My cars')).toHaveValue('My cars at night');
    turn(768);
    expect(nameIn('My cars')).toHaveValue('My cars at night');
    expect(screen.queryByRole('dialog', { name: 'Filters' })).toBeNull();
  },
);

test('a filter nobody changed in the sheet does not take the place of the results', async () => {
  const { user, turn } = renderEvents('?filter=mine', 768);
  await screen.findByText('Results');
  await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
  await user.click(screen.getByRole('menuitem', { name: /^Edit conditions/ }));
  await screen.findByRole('region', { name: 'My cars: conditions' });
  turn(1180);
  expect(inEditor('My cars')).toBeNull();
});

test.each<[number, number]>([
  [820, 1180],
  [1180, 820],
])(
  'the question about leaving can still be answered when turned from %i to %i px',
  async (from, to) => {
    const { user, turn } = renderEvents(MINE_EDIT, from);
    await renamed(user, 'My cars');
    await user.click(
      from === 820
        ? (close('My cars') as HTMLElement)
        : screen.getByRole('button', { name: 'Back to the results' }),
    );
    await screen.findByRole('dialog', { name: 'Leave the filter?' });
    turn(to);
    expect(asksToLeave()?.closest('[inert]')).toBeNull();
    await answerLeaving(user, 'Keep editing');
    expect(nameIn('My cars')).toHaveValue('My cars at night');
  },
);

const SHEET = 768;
test.each([1600, 820, 375, SHEET])(
  'a filter deleted elsewhere while I change it keeps its editor at %i px, and the copy takes its place',
  async (width) => {
    const { user, box } = renderEvents(width === SHEET ? '?filter=mine' : MINE_EDIT, width);
    if (width === SHEET) {
      await screen.findByText('Results');
      await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
      await user.click(screen.getByRole('menuitem', { name: /^Edit conditions/ }));
    }
    await renamed(user, 'My cars');
    box.deleteFilter('mine');
    // The list is read again, as after any write.
    act(() => {
      window.dispatchEvent(new Event(MODULES_CHANGED));
    });
    const line = await screen.findByText(/^This filter was deleted elsewhere/);
    expect(line).toHaveTextContent('My cars at night');
    expect(line.closest('[inert]')).toBeNull();
    const editor = within(inEditor('My cars') as HTMLElement);
    expect(editor.getByRole('button', { name: 'Save' })).toBeDisabled();

    await user.click(editor.getAllByRole('button', { name: 'Save as copy' })[0] as HTMLElement);
    const dialog = await screen.findByRole('dialog', { name: 'Save as copy' });
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(inEditor('My cars')).toBeNull();
    });
    expect(asksToLeave()).toBeNull();
  },
);

test('a filter deleted elsewhere that I did not change closes its editor', async () => {
  const { box } = renderEvents(MINE_EDIT, 1600);
  await screen.findByRole('region', { name: 'My cars: conditions' });
  box.deleteFilter('mine');
  act(() => {
    window.dispatchEvent(new Event(MODULES_CHANGED));
  });
  await waitFor(() => {
    expect(inEditor('My cars')).toBeNull();
  });
});

test('a filter deleted elsewhere closes once its changes are discarded', async () => {
  const { user, box } = renderEvents(MINE_EDIT, 1600);
  await renamed(user, 'My cars');
  box.deleteFilter('mine');
  act(() => {
    window.dispatchEvent(new Event(MODULES_CHANGED));
  });
  await screen.findByText(/^This filter was deleted elsewhere/);
  await user.click(screen.getByRole('button', { name: 'Discard' }));
  await waitFor(() => {
    expect(inEditor('My cars')).toBeNull();
  });
});

test.each<[number, number]>([
  [820, 1180],
  [1180, 820],
])(
  'the question about deleting a filter stays on top when turned from %i to %i px',
  async (from, to) => {
    const { user, turn } = renderEvents(MINE_EDIT, from);
    await screen.findByRole('region', { name: 'My cars: conditions' });
    await user.click(screen.getByRole('button', { name: 'Delete filter' }));
    turn(to);
    const ask = await screen.findByRole('dialog', { name: 'Delete My cars?' });
    expect(ask.closest('[inert]')).toBeNull();
    await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('dialog', { name: 'Delete My cars?' })).toBeNull();
    expect(inEditor('My cars')).toBeInTheDocument();
  },
);

test.each<[number, number]>([
  [820, 1180],
  [1180, 820],
])('a page turned from %i to %i px with a question open scrolls again', async (from, to) => {
  const { user, turn } = renderEvents(MINE_EDIT, from);
  await screen.findByRole('region', { name: 'My cars: conditions' });
  await user.click(screen.getByRole('button', { name: 'Delete filter' }));
  turn(to);
  const ask = await screen.findByRole('dialog', { name: 'Delete My cars?' });
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  turn(1180);
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(document.body.style.overflow).toBe('');
});

test("another address, such as the browser's Back, asks before a changed filter is left", async () => {
  const { user } = renderEvents('?newFilter=notify', 375);
  await renamed(user, 'New filter');
  const here = window.location.hash;
  window.location.hash = '#/live';
  await answerLeaving(user, 'Keep editing');
  expect(window.location.hash).toBe(here);
  expect(inEditor('New filter')).toBeInTheDocument();

  window.location.hash = '#/live';
  await answerLeaving(user, 'Discard changes');
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  expect(asksToLeave()).toBeNull();
});

test('another address leaves a new filter that nobody touched without a question', async () => {
  renderEvents('?newFilter=notify', 375);
  await screen.findByRole('region', { name: 'New filter: conditions' });
  window.location.hash = '#/live';
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(window.location.hash).toBe('#/live');
  expect(asksToLeave()).toBeNull();
});

test('New filter by name with Notify me turned off is saved without telling me', async () => {
  const { user, box } = renderEvents('?newFilterFor=vehicle-van&newFilterName=Grey%20van', 375);
  const editor = await screen.findByRole('region', { name: 'Grey van: conditions' });
  await user.click(await within(editor).findByRole('switch', { name: 'Notify me' }));
  await user.click(within(editor).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(true);
  });
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'New filter' })).toBeNull();
  });
  expect(box.asked.some((one) => one.path.endsWith('/subscription') && one.method === 'PUT')).toBe(
    false,
  );
});

test("a phone makes a new filter from the picker's menu, with Notify me off as on a wide screen", async () => {
  const { user, box } = renderEvents('?show=detections', 375);
  await screen.findByText('Results');
  await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
  await user.click(screen.getByRole('menuitem', { name: 'New filter' }));
  const dialog = await screen.findByRole('dialog', { name: 'New filter' });
  expect(
    await within(dialog).findByRole('region', { name: 'New filter: conditions' }),
  ).toBeInTheDocument();
  expect(await within(dialog).findByRole('switch', { name: 'Notify me' })).not.toBeChecked();
  expect(box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(false);
});

test.each([1600, 375])(
  'New filter asked for from the Notifications tab opens the editor at %i px with Notify me on, and makes nothing',
  async (width) => {
    const { box } = renderEvents('?newFilter=notify', width);
    const editor = await screen.findByRole('region', { name: 'New filter: conditions' });
    expect(await within(editor).findByRole('switch', { name: 'Notify me' })).toBeChecked();
    expect(box.asked.some((one) => one.method === 'POST' && one.path === 'filters')).toBe(false);
    // Once: Back does not open it again.
    await waitFor(() => {
      expect(window.location.hash).not.toContain('newFilter');
    });
  },
);

test('on a filter that notifies me, the pane shows only Why is this here?; opened, it ends with Pause notifications for 1 h', async () => {
  const { box, user, asked } = renderEvents('?filter=rule-door', 1600);
  await screen.findByText('Results');
  const pane = screen.getByRole('complementary', { name: 'Player' });
  // Why: asked of the server only when opened (this fake box has no answer: one quiet line).
  const why = await within(pane).findByRole('button', { name: 'Why is this here?' });
  expect(asked.some((one) => one.endsWith('/explain'))).toBe(false);
  // The pause is the panel's, not the pane's.
  expect(within(pane).queryByRole('button', { name: /^Pause notifications/ })).toBeNull();
  await user.click(why);
  expect(
    await within(pane).findByText('This could not be worked out just now.'),
  ).toBeInTheDocument();
  expect(asked.some((one) => /\/events\/[^/]+\/explain$/.test(one))).toBe(true);
  expect(within(pane).queryByText(/Working it out|Loading/)).toBeNull();
  await user.click(
    await within(pane).findByRole('button', { name: 'Pause notifications for 1 h' }),
  );
  await waitFor(() => {
    const put = box.asked.find(
      (one) => one.method === 'PUT' && one.path === 'filters/rule-door/subscription',
    );
    expect(Date.parse((put?.body as { pausedUntil: string }).pausedUntil)).toBeGreaterThan(
      Date.now(),
    );
  });
  expect(
    await within(pane).findByText(/^Notifications paused until \d\d:\d\d$/),
  ).toBeInTheDocument();
  // Closed again, the pane holds the link alone.
  await user.click(why);
  expect(within(pane).queryByText(/paused until/)).toBeNull();
});

test("a saved filter's urgent events come first under Critical, as Alerts had them", async () => {
  renderEvents('?filter=rule-door', 1600);
  await screen.findByText('Results');
  await waitFor(() => {
    expect(current()).toHaveAttribute('data-event-id', 'e-urgent');
  });
  expect(screen.getByRole('heading', { name: 'Critical' })).toBeInTheDocument();
});

test('on a phone the editor is its own full-screen sheet, named for the filter, not inside the Filters sheet', async () => {
  const { user } = renderEvents('?filter=rule-door', 375);
  await screen.findByText('Results');
  await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
  await user.click(screen.getByRole('menuitem', { name: /^Edit conditions/ }));
  const filters = await screen.findByRole('dialog', { name: 'Filters' });
  expect(
    within(filters).queryByRole('region', { name: 'Front door people: conditions' }),
  ).toBeNull();
  expect(within(filters).queryByText('Hide the conditions')).toBeNull();
  await user.click(within(filters).getByRole('button', { name: 'Edit Front door people' }));
  const sheet = await screen.findByRole('dialog', { name: 'Front door people' });
  expect(
    within(sheet).getByRole('region', { name: 'Front door people: conditions' }),
  ).toBeInTheDocument();
  expect(screen.queryByRole('dialog', { name: 'Filters' })).toBeNull();
  // One page in the sheet: the cameras in place, no panel and no second sheet.
  expect(within(sheet).getByRole('region', { name: 'Cameras' })).toBeInTheDocument();
  expect(within(sheet).queryByRole('button', { name: 'Back' })).toBeNull();
  expect(screen.queryByRole('dialog', { name: 'Cameras' })).toBeNull();
});

/** An event the lists do not hold (another camera), as the box answers it by id. */
const FAR: EventHit = (() => {
  const base = FAKE_DETECTIONS[0];
  if (base === undefined) throw new Error('no detection');
  const hit = hitOfRow({ ...base, cameraId: 'porch', id: 'event-far', eventId: 'event-far' });
  return { ...hit, event: { ...hit.event, id: 'event-far' }, feedRow: undefined };
})();

test("a notice's link plays its event on a cold load, outside the list shown, after the address is put back", async () => {
  window.location.hash = eventHref('event-far');
  const { user } = renderEvents('?event=event-far', { width: 1600, kept: { 'event-far': FAR } });
  const pane = screen.getByRole('complementary', { name: 'Player' });
  expect(await within(pane).findByRole('region', { name: 'Porch' })).toBeInTheDocument();
  await screen.findByText('Results');
  // The address is the list's again; the event keeps playing, and no row is marked selected.
  await waitFor(() => {
    expect(window.location.hash).not.toContain('event=');
  });
  expect(within(pane).getByRole('region', { name: 'Porch' })).toBeInTheDocument();
  expect(current()).toBeNull();
  // A result chosen plays in its place.
  const first = rowButton('d-person');
  if (first === null) throw new Error('no result');
  await user.click(first);
  expect(await within(pane).findByRole('region', { name: 'Gate' })).toBeInTheDocument();
  expect(current()).toHaveAttribute('data-event-id', 'd-person');
});

test("a notice's link to an event the list holds selects its row (a feed row by its event)", async () => {
  renderEvents('?event=event-d-car', { width: 1600 });
  await screen.findByText('Results');
  await waitFor(() => {
    expect(current()).toHaveAttribute('data-event-id', 'd-car');
  });
  // The box's by-id answer (a 404 here) says nothing over a row the list holds.
  expect(screen.queryByText('This event is no longer kept.')).toBeNull();
  // Up and Down go on from its row.
  rowButton('d-car')?.focus();
  await userEvent.keyboard('{ArrowUp}');
  expect(current()).toHaveAttribute('data-event-id', 'd-person');
});

test("on a phone a notice's link to an event the list holds opens it, with no word of it gone", async () => {
  renderEvents('?event=event-d-car', 375);
  await screen.findByText('Results');
  expect(await screen.findByRole('dialog')).toBeInTheDocument();
  expect(screen.queryByText('This event is no longer kept.')).toBeNull();
});

test("Up or Down from a notice's event the list does not hold starts at the newest result", async () => {
  renderEvents('?event=event-far', { width: 1600, kept: { 'event-far': FAR } });
  const pane = screen.getByRole('complementary', { name: 'Player' });
  expect(await within(pane).findByRole('region', { name: 'Porch' })).toBeInTheDocument();
  await screen.findByText('Results');
  // A modifier or a dialog keeps the keys from the results: the link stays.
  const region = document.querySelector<HTMLElement>('li[data-event-id]')?.closest('div');
  if (region === null || region === undefined) throw new Error('no results');
  region.tabIndex = -1;
  region.focus();
  await userEvent.keyboard('{Alt>}{ArrowDown}{/Alt}');
  expect(within(pane).getByRole('region', { name: 'Porch' })).toBeInTheDocument();
  await userEvent.keyboard('{ArrowDown}');
  expect(current()).toHaveAttribute('data-event-id', 'd-person');
  expect(await within(pane).findByRole('region', { name: 'Gate' })).toBeInTheDocument();
});

test("a notice's link to an event no longer kept says so, on a wide screen and on a phone", async () => {
  renderEvents('?event=event-gone', 1600);
  const pane = screen.getByRole('complementary', { name: 'Player' });
  expect(await within(pane).findByText('This event is no longer kept.')).toBeInTheDocument();
  expect(within(pane).queryByRole('region')).toBeNull();
  cleanup();

  const phone = renderEvents('?event=event-gone', 375);
  expect(await screen.findByText('This event is no longer kept.')).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).toBeNull();
  await screen.findByText('Results');
  const first = rowButton('d-person');
  if (first === null) throw new Error('no result');
  await phone.user.click(first);
  expect(await screen.findByRole('dialog')).toBeInTheDocument();
  expect(screen.queryByText('This event is no longer kept.')).toBeNull();
});

test("on a phone a notice's link opens its event's player sheet", async () => {
  renderEvents('?event=event-far', { width: 375, kept: { 'event-far': FAR } });
  // The sheet is titled by the event's camera.
  expect(await screen.findByRole('dialog', { name: /Porch/ })).toBeInTheDocument();
});
