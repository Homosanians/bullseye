import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel, EventKind } from '../../api/types';
import { chooseOption } from '../../test/chooseOption';
import { LiveSocketContext } from '../../video/context';
import { FakeSocket } from '../../video/fakes';
import { AREAS, type Area } from '../areas';
import { Search } from '../Search';

const area = AREAS.find((candidate) => candidate.id === 'search') as Area;
const NOW = Date.parse('2026-10-24T12:00:00Z');

beforeEach(() => {
  // Only the clock is fixed: timers are real, so that waits keep working.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/search';
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  window.location.hash = '';
});

interface Options {
  path?: string;
  as?: 'live';
  /** Changes what the search answers: the path and the parsed body in, the body out. */
  answer?: (url: URL, body: unknown) => unknown;
  kinds?: EventKind[];
}

function renderSearch({ path = '', as, answer, kinds }: Options = {}) {
  const box = createMockControlPlane(NOW, as ? { as } : {});
  const sent: URL[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'http://box');
    if (url.pathname.endsWith('/search/events')) sent.push(url);
    if (kinds && url.pathname.endsWith('/events/kinds')) {
      return new Response(JSON.stringify({ items: kinds }), {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      });
    }
    const response = await box.fetch(input, init);
    if (!answer || !response.ok || !url.pathname.endsWith('/search/events')) return response;
    return new Response(JSON.stringify(answer(url, await response.json())), {
      status: response.status,
      headers: response.headers,
    });
  };
  const api = createApiClient({ fetch });
  const sockets: FakeSocket[] = [];
  const view = render(
    <ApiContext value={api}>
      <LiveSocketContext
        value={(url) => {
          const socket = new FakeSocket(url);
          sockets.push(socket);
          return socket;
        }}
      >
        <Search area={area} path={path} />
      </LiveSocketContext>
    </ApiContext>,
  );
  return { box, sent, sockets, user: userEvent.setup(), ...view };
}

const COUNT = /^[\d,]+\+? results?$/;
const loaded = () => screen.findByText(COUNT);
/** The results, one element each, whatever the layout. */
const results = () =>
  [...document.querySelectorAll<HTMLElement>('section[aria-label] ul > li')].filter(
    (item) => item.closest('[role="dialog"]') === null,
  );
const last = (urls: URL[]) => {
  const url = urls.at(-1);
  if (!url) throw new Error('no search was sent');
  return url;
};

async function openFilters(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: /^Filters/ }));
  return screen.findByRole('dialog', { name: 'Filters' });
}

test('the screen opens on the last twenty four hours of events newest first under day headings', async () => {
  const { sent } = renderSearch();
  await loaded();

  const first = sent[0];
  expect(first?.searchParams.get('from')).toBe(new Date(NOW - 86_400_000).toISOString());
  expect(first?.searchParams.get('to')).toBe(new Date(NOW).toISOString());
  expect(screen.getByRole('combobox', { name: 'Time' })).toHaveTextContent('Last 24 hours');

  const headings = screen
    .getAllByRole('heading', { level: 3 })
    .map((heading) => heading.textContent);
  expect(headings[0]).toBe('Today');
  expect(headings).toContain('Yesterday');

  const times = [...document.querySelectorAll('section[aria-label] time')].map((time) =>
    Date.parse(time.getAttribute('datetime') ?? ''),
  );
  expect(times.length).toBeGreaterThan(5);
  expect(times).toEqual([...times].sort((a, b) => b - a));
});

test('a person from two sources is two checkboxes and two labels', async () => {
  const { user } = renderSearch({
    kinds: [
      { source: 'onvif_profile_t', kind: 'person' },
      { source: 'onvif_profile_m', kind: 'person' },
      { source: 'onvif_profile_m', kind: 'vehicle' },
    ],
  });
  await loaded();
  const sheet = await openFilters(user);

  const people = within(sheet).getAllByRole('checkbox', { name: /^Person/ });
  expect(people).toHaveLength(2);
  expect(
    people.map((box) => box.getAttribute('aria-label') ?? box.closest('label')?.textContent),
  ).toEqual(['Person from Camera alarms', 'Person from Camera analytics']);
  expect(within(sheet).getByRole('checkbox', { name: 'Camera alarms' })).toBeInTheDocument();
  expect(within(sheet).getByRole('checkbox', { name: 'Camera analytics' })).toBeInTheDocument();
});

test('ticking a whole source sends the source and ticking one kind sends the pair', async () => {
  const { user, sent } = renderSearch({
    kinds: [
      { source: 'onvif_profile_t', kind: 'motion' },
      { source: 'onvif_profile_m', kind: 'person' },
      { source: 'onvif_profile_m', kind: 'vehicle' },
    ],
  });
  await loaded();
  const sheet = await openFilters(user);

  await user.click(within(sheet).getByRole('checkbox', { name: 'Camera analytics' }));
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('source')).toEqual(['onvif_profile_m']);
  });
  expect(last(sent).searchParams.getAll('type')).toEqual([]);
  // The whole branch is ticked: both of its kinds show it.
  expect(within(sheet).getByRole('checkbox', { name: /^Person/ })).toBeChecked();
  expect(within(sheet).getByRole('checkbox', { name: /^Vehicle/ })).toBeChecked();

  // Clearing one kind of a whole source leaves the other as a pair.
  await user.click(within(sheet).getByRole('checkbox', { name: /^Person/ }));
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('type')).toEqual(['onvif_profile_m.vehicle']);
  });
  expect(last(sent).searchParams.getAll('source')).toEqual([]);

  // Clearing the branch clears what is left of it, and one kind of another source sends its pair.
  await user.click(within(sheet).getByRole('checkbox', { name: 'Camera analytics' }));
  await user.click(within(sheet).getByRole('checkbox', { name: 'Camera analytics' }));
  await user.click(within(sheet).getByRole('checkbox', { name: 'Camera analytics' }));
  await user.click(within(sheet).getByRole('checkbox', { name: /^Motion/ }));
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('type')).toEqual(['onvif_profile_t.motion']);
  });
  expect(last(sent).searchParams.getAll('source')).toEqual([]);
});

test('filters are kept in the address and the address restores them', async () => {
  const first = renderSearch();
  await loaded();
  await chooseOption('Time', 'Yesterday', first.user);
  const sheet = await openFilters(first.user);
  await first.user.click(within(sheet).getByRole('checkbox', { name: 'Gate' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/search?tab=events&range=yesterday&camera=gate');
  });
  first.unmount();

  const again = renderSearch({ path: '?tab=events&range=yesterday&camera=gate' });
  await loaded();
  expect(screen.getByRole('combobox', { name: 'Time' })).toHaveTextContent('Yesterday');
  expect(screen.getByRole('button', { name: 'Remove Gate' })).toBeInTheDocument();
  expect(last(again.sent).searchParams.getAll('camera')).toEqual(['gate']);
  const { from, to } = Object.fromEntries(last(again.sent).searchParams);
  // Yesterday is the day before today in the zone of the box: here UTC.
  expect([from, to]).toEqual(['2026-10-23T00:00:00.000Z', '2026-10-24T00:00:00.000Z']);
  // Every result is the gate's.
  for (const item of results()) expect(item).toHaveTextContent('Gate');
});

test('load more pages by next and no result appears twice', async () => {
  let firstOfFirstPage: unknown = null;
  const { user, sent } = renderSearch({
    path: '?range=30d',
    answer: (url, body) => {
      const page = body as { items: { event: { id: string } }[] };
      if (url.searchParams.get('before') === null) {
        firstOfFirstPage = page.items[0];
        return page;
      }
      // A late event can show on a second page too: the first result again at its head.
      return { ...page, items: [firstOfFirstPage, ...page.items] };
    },
  });
  await loaded();
  expect(results()).toHaveLength(50);

  await user.click(screen.getByRole('button', { name: 'Load more' }));
  await waitFor(() => {
    expect(results()).toHaveLength(100);
  });
  const cursor = last(sent).searchParams.get('before');
  expect(cursor).toMatch(/^hit-\d{4}$/);
  // The range of the first page is the range of the pages after it.
  expect(last(sent).searchParams.get('from')).toBe(sent[0]?.searchParams.get('from'));
  expect(last(sent).searchParams.get('to')).toBe(sent[0]?.searchParams.get('to'));
  const times = results().map((item) => item.querySelector('time')?.getAttribute('datetime'));
  expect(times).toHaveLength(100);
  expect([...times].map((time) => Date.parse(time ?? ''))).toEqual(
    [...times].map((time) => Date.parse(time ?? '')).sort((a, b) => b - a),
  );
});

test('the count says a thousand plus when there are more', async () => {
  renderSearch({ path: '?range=30d' });
  expect(await screen.findByText('1,000+ results')).toBeInTheDocument();
});

test('a result with no end is happening now and the others have a length', async () => {
  renderSearch({ path: '?range=30d&camera=gate' });
  await loaded();
  const text = results().map((item) => item.textContent);
  expect(text.some((row) => row.includes('Happening now'))).toBe(true);
  expect(text.some((row) => /\d s(?!\w)/.test(row))).toBe(true);
});

test('a result tells its kind and its source apart and a box event has no picture', async () => {
  renderSearch({ path: '?range=30d' });
  await loaded();
  const rows = results();
  const person = rows.find((row) => row.textContent.includes('Person'));
  expect(person).toHaveTextContent('Camera analytics');
  const box = rows.find((row) => row.textContent.includes('The box'));
  expect(box).toBeDefined();
  // A box event is no button and has no picture slot, only its own mark.
  expect(within(box as HTMLElement).queryByRole('button')).not.toBeInTheDocument();
  expect((box as HTMLElement).querySelector('[data-still]')).toBeNull();
});

test('an expired result shows why in a few words and has no menu', async () => {
  renderSearch({
    answer: (_url, body) => {
      const page = body as { items: { footage: string; event: { cameraId: string | null } }[] };
      const items = page.items.map((hit) =>
        hit.event.cameraId === null ? hit : { ...hit, footage: 'expired' },
      );
      return { ...page, items };
    },
  });
  await loaded();
  const camera = results().find((row) => !row.textContent.includes('The box'));
  expect(camera).toHaveTextContent('Footage removed');
  expect(within(camera as HTMLElement).queryByRole('button', { name: 'More' })).toBeNull();
  expect((camera as HTMLElement).querySelector('[data-still]')).toBeNull();
});

test('a live only user sees their camera events with no menu and the reason in words', async () => {
  renderSearch({ as: 'live', path: '?range=30d' });
  await loaded();
  // The recorder's own outage is for everyone and about no camera; every camera event is the gate's.
  const rows = results().filter((row) => !row.textContent.includes('The box'));
  expect(rows.length).toBeGreaterThan(0);
  for (const row of rows) {
    expect(row).toHaveTextContent('Gate');
    expect(row).toHaveTextContent('Live view only');
    expect(within(row).queryByRole('button', { name: 'More' })).toBeNull();
    expect(row.querySelector('[data-still]')).toBeNull();
  }
});

test('the empty and the error states say what to do', async () => {
  const empty = renderSearch({ answer: () => ({ items: [], total: { count: 0, more: false } }) });
  expect(
    await screen.findByText('Nothing matches. Try a longer time or fewer filters.'),
  ).toBeInTheDocument();
  expect(screen.getByText('0 results')).toBeInTheDocument();
  empty.unmount();

  let failing = true;
  const box = createMockControlPlane(NOW);
  const api = createApiClient({
    fetch: (input, init) =>
      failing && input.includes('/search/events')
        ? Promise.resolve(
            new Response(JSON.stringify({ title: 'The search is down' }), {
              status: 500,
              headers: { 'Content-Type': 'application/problem+json' },
            }),
          )
        : box.fetch(input, init),
  });
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <LiveSocketContext value={(url) => new FakeSocket(url)}>
        <Search area={area} path="" />
      </LiveSocketContext>
    </ApiContext>,
  );
  const alert = await screen.findByRole('alert');
  await waitFor(() => {
    expect(alert).toHaveTextContent('The search could not be run.');
  });
  failing = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  await loaded();
});

function say(socket: FakeSocket | undefined, event: BoxEventModel) {
  act(() => {
    socket?.text({ type: 'event', event });
  });
}

function arriving(id: string, overrides: Partial<BoxEventModel> = {}): BoxEventModel {
  return {
    id,
    source: 'onvif_profile_m',
    kind: 'person',
    cameraId: 'gate',
    severity: 'info',
    start: new Date(NOW - 1000).toISOString(),
    end: null,
    message: 'Gate: person',
    ...overrides,
  };
}

test('an event that arrives after the search shows in the banner and show reloads', async () => {
  const { user, sent, sockets } = renderSearch({ path: '?camera=gate' });
  await loaded();
  expect(sockets).toHaveLength(1);

  say(sockets[0], arriving('late-1'));
  say(sockets[0], arriving('late-1'));
  say(sockets[0], arriving('late-2'));
  // Another camera, and a start before the range: not for this search.
  say(sockets[0], arriving('other-camera', { cameraId: 'yard' }));
  say(sockets[0], arriving('too-old', { start: new Date(NOW - 3 * 86_400_000).toISOString() }));
  // An event the list already holds is not new.
  const known = results().length;
  expect(known).toBeGreaterThan(0);

  const banner = await screen.findByRole('button', { name: '2 new results · Show' });
  const before = sent.length;
  await user.click(banner);
  await waitFor(() => {
    expect(sent.length).toBe(before + 1);
  });
  expect(last(sent).searchParams.get('before')).toBeNull();
  await loaded();
  expect(screen.queryByRole('button', { name: /new results? · Show/ })).toBeNull();
});

test('a new event with no match for the filters does not show in the banner', async () => {
  const { sockets } = renderSearch({ path: '?type=onvif_profile_t.motion' });
  await loaded();
  say(sockets[0], arriving('person-now'));
  say(sockets[0], arriving('motion-now', { source: 'onvif_profile_t', kind: 'motion' }));
  expect(await screen.findByRole('button', { name: '1 new result · Show' })).toBeInTheDocument();
});

test('the events socket closes when the screen goes away', async () => {
  const { sockets, unmount } = renderSearch();
  await loaded();
  expect(sockets[0]?.closed).toBe(false);
  unmount();
  expect(sockets[0]?.closed).toBe(true);
});

test('a camera in the address that the box does not list stays in the filters so it can be cleared', async () => {
  const { user } = renderSearch({ path: '?camera=ghost' });
  await loaded();
  await user.click(screen.getByRole('button', { name: 'Remove ghost' }));
  expect(screen.queryByRole('button', { name: 'Remove ghost' })).toBeNull();
});
