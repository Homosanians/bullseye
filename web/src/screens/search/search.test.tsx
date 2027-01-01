import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import facesManifest from '../../modules/faces/manifest.json';
import {
  PROBLEM_MODULE_OFF,
  type BoxEventModel,
  type EventHit,
  type EventKind,
} from '../../api/types';
import { chooseTime, timeField } from '../../test/chooseTime';
import { LiveSocketContext } from '../../video/context';
import { FakeSocket } from '../../video/fakes';
import { RecordedPlayer } from '../../video/recordedPlayer';
import { STILL_AT_HEADER, StillLoader, StillLoaderContext } from '../../search/stills';
import { AREAS, type Area } from '../areas';
import { Events } from '../events/Events';
import { legacyEventsHref } from '../events/eventsAddress';
import { cssClass } from '../../test/cssClass';
import searchStyles from './search.module.css';
import titleCountStyles from '../../components/TitleCount.module.css';

// The days of the box are the zone's: pinned here, whatever zone the test runs in.
vi.mock('./searchZone', async (importOriginal) => ({
  ...(await importOriginal<typeof import('./searchZone')>()),
  searchZone: () => 'UTC',
}));

const area = AREAS.find((candidate) => candidate.id === 'events') as Area;

/**
 * Search is the Events page now: an old Search address opens it on the same results, so
 * these tests give it the address an old `#/search?…` turns into.
 */
const eventsPathOf = (searchPath: string) =>
  (legacyEventsHref('search', searchPath) ?? '').slice('#/events'.length);
const NOW = Date.parse('2026-10-24T12:00:00Z');

beforeEach(() => {
  // Only the clock is fixed: timers are real, so that waits keep working.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/events';
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  // jsdom fails to match :focus-within while a dialog that goes takes the focus from a link in it.
  if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
  window.location.hash = '';
});

interface Options {
  path?: string;
  as?: 'live';
  /** Changes what the search answers: the path and the parsed body in, the body out. */
  answer?: (url: URL, body: unknown) => unknown;
  kinds?: EventKind[];
  /** Holds the answer of `events/kinds` until it settles. */
  kindsLate?: Promise<void>;
  /** Answers the clip download instead of the mock: a response, or null for the mock's. */
  clip?: (url: URL, init?: RequestInit) => Promise<Response> | null;
  /** Holds an answer until the promise settles. */
  hold?: (url: URL) => Promise<void> | null;
  /** The loader of the results' pictures; the app's own when left out. */
  stills?: StillLoader;
}

function renderSearch({
  path = '',
  as,
  answer,
  kinds,
  kindsLate,
  hold,
  clip,
  stills,
}: Options = {}) {
  const box = createMockControlPlane(NOW, as ? { as } : {});
  const sent: URL[] = [];
  const fetch: Fetch = async (input, init) => {
    const url = new URL(input, 'http://box');
    const clipped = url.pathname.endsWith('/clip') ? clip?.(url, init) : null;
    if (clipped) return clipped;
    if (url.pathname.endsWith('/search/events')) {
      sent.push(url);
      await hold?.(url);
    }
    if (kinds && url.pathname.endsWith('/events/kinds')) {
      await kindsLate;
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
      <StillLoaderContext value={stills ?? null}>
        <LiveSocketContext
          value={(url) => {
            const socket = new FakeSocket(url);
            sockets.push(socket);
            return socket;
          }}
        >
          <Events area={area} path={eventsPathOf(path)} />
        </LiveSocketContext>
      </StillLoaderContext>
    </ApiContext>,
  );
  return { box, sent, sockets, user: userEvent.setup(), ...view };
}

/** The title of the count over the results (TitleCount): "Results 50+". */
const COUNT = 'Results';
/** The count over the results, title and figure ("Results 50+"), once the results are in. */
const loaded = async () => {
  const title = await screen.findByText(COUNT);
  return title.parentElement ?? title;
};
/** The results, one element each, whatever the layout. */
const results = () =>
  [...document.querySelectorAll<HTMLElement>('section section[aria-label] > ul > li')].filter(
    (item) => item.closest('[role="dialog"]') === null,
  );
const last = (urls: URL[]) => {
  const url = urls.at(-1);
  if (!url) throw new Error('no search was sent');
  return url;
};

/** The Filters sheet opens from the saved filters' menu's last row: one filter control. */
async function openFilters(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: /^Saved filter/ }));
  await user.click(await screen.findByRole('menuitem', { name: /^Edit conditions/ }));
  return screen.findByRole('dialog', { name: 'Filters' });
}

test('the screen opens on the last twenty four hours of events newest first under day headings', async () => {
  const { sent } = renderSearch();
  await loaded();

  const first = sent[0];
  expect(first?.searchParams.get('from')).toBe(new Date(NOW - 86_400_000).toISOString());
  expect(first?.searchParams.get('to')).toBe(new Date(NOW).toISOString());
  expect(timeField()).toHaveTextContent('Last 24 hours');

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

const KINDS: EventKind[] = [
  { source: 'onvif_profile_t', kind: 'motion', class: 'alarm' },
  { source: 'onvif_profile_t', kind: 'tamper', class: 'alarm' },
  { source: 'onvif_profile_m', kind: 'person', class: 'alarm' },
  { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage', class: 'status' },
  {
    source: 'onvif_profile_t',
    kind: 'vendor.Monitoring/OperatingTime/LastReboot',
    class: 'status',
  },
  { source: 'system', kind: 'storage_problem', class: 'status' },
  { source: 'server_motion', kind: 'motion', class: 'alarm' },
];

test('the event types are detections only, one group for each source', async () => {
  const { user } = renderSearch({ kinds: KINDS });
  await loaded();
  const sheet = await openFilters(user);

  expect(within(sheet).getByRole('button', { name: 'Event type' })).toBeInTheDocument();
  const groups = within(sheet)
    .getByRole('group', { name: 'Event type' })
    .querySelectorAll(':scope > ul > li > div input');
  expect([...groups].map((box) => box.closest('label')?.textContent)).toEqual([
    'Camera alarms',
    'Camera analytics',
    'Bullseye motion',
  ]);
  // A kind's label says what it is, not where it comes from: its group does that.
  expect(
    within(sheet).getByRole('checkbox', { name: 'Motion, Camera alarms' }),
  ).toBeInTheDocument();
  expect(
    within(sheet).getByRole('checkbox', { name: 'Person, Camera analytics' }),
  ).toBeInTheDocument();
  expect(
    within(sheet).getByRole('checkbox', { name: 'Motion, Bullseye motion' }),
  ).toBeInTheDocument();
  // The diagnostics are for Logs: the camera's status reports and the server's own events.
  expect(within(sheet).queryByRole('checkbox', { name: /CPU usage|Restart|Storage/ })).toBeNull();
  expect(within(sheet).queryByRole('checkbox', { name: /^(Server|Camera status)$/ })).toBeNull();
  // Each kind leads with its glyph; a group (a source) has none, and
  // Bullseye's plain motion, never drawn, keeps the glyph's room.
  const kindOf = (name: string) =>
    within(sheet)
      .getByRole('checkbox', { name })
      .closest('label')
      ?.querySelector('[data-kind-icon]');
  expect(kindOf('Person, Camera analytics')).toHaveAttribute('data-kind-icon', 'person');
  expect(kindOf('Motion, Camera alarms')).toHaveAttribute('data-kind-icon', 'motion');
  expect(kindOf('Motion, Bullseye motion')).toHaveAttribute('data-kind-icon', 'motion');
  for (const group of groups) {
    expect(group.closest('label')?.querySelector('[data-kind-icon], [data-kind-room]')).toBeNull();
  }
});

test('an address that names a diagnostic drops it silently and searches what is left', async () => {
  const { sent } = renderSearch({
    kinds: KINDS,
    path: '?type=onvif_profile_t.vendor.Monitoring%2FOperatingTime%2FLastReboot&source=system&type=onvif_profile_t.motion',
  });
  await loaded();

  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h&type=onvif_profile_t.motion');
  });
  expect(last(sent).searchParams.getAll('type')).toEqual(['onvif_profile_t.motion']);
  expect(last(sent).searchParams.getAll('source')).toEqual([]);
  expect(screen.getByRole('button', { name: 'Remove Motion, Camera alarms' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Remove (Restart|Server)/ })).toBeNull();
});

test('an address with a status kind keeps it, without a group, until the kinds arrive, then drops it', async () => {
  let answerKinds: () => void = () => undefined;
  const kindsLate = new Promise<void>((resolve) => {
    answerKinds = resolve;
  });
  renderSearch({
    kinds: KINDS,
    kindsLate,
    path: '?type=onvif_profile_t.vendor.Monitoring%2FProcessorUsage&type=onvif_profile_t.motion',
  });
  await loaded();
  // Not classed yet: the chip says the kind and claims no group.
  expect(screen.getByRole('button', { name: 'Remove CPU usage' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /Remove CPU usage, / })).toBeNull();

  answerKinds();
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h&type=onvif_profile_t.motion');
  });
  expect(screen.queryByRole('button', { name: /^Remove CPU usage/ })).toBeNull();
  expect(screen.getByRole('button', { name: 'Remove Motion, Camera alarms' })).toBeInTheDocument();
});

test('the same words from the camera alarms and its analytics are in two groups', async () => {
  const { user } = renderSearch({
    kinds: [
      { source: 'onvif_profile_t', kind: 'person', class: 'alarm' },
      { source: 'onvif_profile_m', kind: 'person', class: 'alarm' },
      { source: 'onvif_profile_m', kind: 'vehicle', class: 'alarm' },
    ],
  });
  await loaded();
  const sheet = await openFilters(user);

  const people = within(sheet).getAllByRole('checkbox', { name: /^Person/ });
  expect(people.map((box) => box.getAttribute('aria-label'))).toEqual([
    'Person, Camera alarms',
    'Person, Camera analytics',
  ]);
});

test('the default is every detection ticked, and it sends no filter', async () => {
  const { user, sent } = renderSearch({ kinds: KINDS });
  await loaded();
  const sheet = await openFilters(user);
  const alarms = within(sheet).getByRole('checkbox', { name: 'Camera alarms' });
  const analytics = within(sheet).getByRole('checkbox', { name: 'Camera analytics' });
  const ours = within(sheet).getByRole('checkbox', { name: 'Bullseye motion' });

  // Shown, not implied: the boxes say what the search holds.
  expect(alarms).toBeChecked();
  expect(analytics).toBeChecked();
  expect(ours).toBeChecked();
  expect(last(sent).searchParams.getAll('type')).toEqual([]);
  expect(last(sent).searchParams.getAll('source')).toEqual([]);
  expect(screen.queryByRole('list', { name: 'Active filters' })).toBeNull();

  // Camera alarms off: the rest is sent, the camera's as kinds and ours as its source.
  await user.click(alarms);
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('type')).toEqual(['onvif_profile_m.person']);
  });
  expect(last(sent).searchParams.getAll('source')).toEqual(['server_motion']);
  // On again is the default again: a clean address.
  await user.click(alarms);
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('source')).toEqual([]);
  });
  expect(window.location.hash).toBe('#/events?show=all&range=24h');

  // One kind out: Camera alarms is mixed; pressing it ticks all of it again.
  await user.click(within(sheet).getByRole('checkbox', { name: 'Tamper, Camera alarms' }));
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('type')).toEqual([
      'onvif_profile_t.motion',
      'onvif_profile_m.person',
    ]);
  });
  expect(alarms).toBePartiallyChecked();
  await user.click(alarms);
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('type')).toEqual([]);
  });
  expect(alarms).toBeChecked();
});

test('clearing every event type finds nothing and says so, and Clear filters goes back to the default', async () => {
  const { user, sent } = renderSearch({ kinds: KINDS });
  await loaded();
  const sheet = await openFilters(user);
  const asked = sent.length;

  await user.click(within(sheet).getByRole('checkbox', { name: 'Camera alarms' }));
  await user.click(within(sheet).getByRole('checkbox', { name: 'Camera analytics' }));
  await user.click(within(sheet).getByRole('checkbox', { name: 'Bullseye motion' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h&type=none');
  });
  expect(within(sheet).getByRole('checkbox', { name: 'Camera alarms' })).not.toBeChecked();
  // Nothing chosen is not everything: no search for it.
  expect(sent.length).toBe(asked + 2);
  await user.click(within(sheet).getByRole('button', { name: 'Close' }));
  expect(await screen.findByText('No event type selected')).toBeInTheDocument();

  const again = await openFilters(user);
  await user.click(within(again).getByRole('button', { name: 'Clear filters' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h');
  });
  expect(within(again).getByRole('checkbox', { name: 'Camera alarms' })).toBeChecked();
});

test('an address with a whole camera source ticks its group and splits when one kind goes', async () => {
  const { user, sent } = renderSearch({ kinds: KINDS, path: '?source=onvif_profile_t' });
  await loaded();
  expect(screen.getByRole('button', { name: 'Remove Camera alarms' })).toBeInTheDocument();
  const sheet = await openFilters(user);

  expect(within(sheet).getByRole('checkbox', { name: 'Motion, Camera alarms' })).toBeChecked();
  expect(within(sheet).getByRole('checkbox', { name: 'Tamper, Camera alarms' })).toBeChecked();
  expect(
    within(sheet).getByRole('checkbox', { name: 'Person, Camera analytics' }),
  ).not.toBeChecked();

  await user.click(within(sheet).getByRole('checkbox', { name: 'Motion, Camera alarms' }));
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('source')).toEqual([]);
  });
  expect(last(sent).searchParams.getAll('type')).toEqual(['onvif_profile_t.tamper']);
  expect(screen.getByRole('button', { name: 'Remove Tamper, Camera alarms' })).toBeInTheDocument();
});

test('the cameras are a tree under All cameras, which ticks them all, shows some and clears them', async () => {
  const { user, sent } = renderSearch();
  await loaded();
  const sheet = await openFilters(user);
  const tree = within(sheet).getByRole('group', { name: 'Cameras' });
  const all = within(tree).getByRole('checkbox', { name: 'All cameras' });
  const boxes = () =>
    within(tree)
      .getAllByRole('checkbox')
      .filter((box) => box !== all);
  // Ticked is shown: with no camera filter every camera is ticked, and no line says so.
  expect(all).toBeChecked();
  expect(within(sheet).queryByText('All cameras', { selector: 'p' })).toBeNull();
  expect(boxes().length).toBeGreaterThan(1);
  for (const box of boxes()) expect(box).toBeChecked();
  expect(last(sent).searchParams.getAll('camera')).toEqual([]);

  // Gate cleared: the others are searched, and the parent is mixed.
  await user.click(within(tree).getByRole('checkbox', { name: 'Gate' }));
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('camera')).toHaveLength(boxes().length - 1);
  });
  expect(last(sent).searchParams.getAll('camera')).not.toContain('gate');
  expect(all).toBePartiallyChecked();

  // A mixed box ticks all, which is no filter again; ticked, it clears all, which shows nothing.
  await user.click(all);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h');
  });
  expect(all).toBeChecked();
  expect(last(sent).searchParams.getAll('camera')).toEqual([]);
  const asked = sent.length;
  await user.click(all);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h&camera=');
  });
  for (const box of boxes()) expect(box).not.toBeChecked();
  expect(screen.getByText('No camera chosen')).toBeInTheDocument();
  expect(sent.length).toBe(asked);

  // While the list is searched, the parent says so and ticks only the cameras that match.
  await user.type(within(sheet).getByRole('searchbox', { name: 'Search cameras' }), 'gat');
  const matching = within(tree).getByRole('checkbox', { name: 'All matching cameras' });
  expect(boxes().map((box) => box.closest('label')?.textContent)).toEqual(['Gate']);
  await user.click(matching);
  await waitFor(() => {
    expect(last(sent).searchParams.getAll('camera')).toEqual(['gate']);
  });
  // A ticked camera that does not match another search stays listed, and its box clears it.
  const field = within(sheet).getByRole('searchbox', { name: 'Search cameras' });
  await user.clear(field);
  await user.type(field, 'yar');
  expect(boxes().map((box) => box.closest('label')?.textContent)).toEqual(['Gate', 'Yard']);
  await user.click(within(tree).getByRole('checkbox', { name: 'Gate' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=24h&camera=');
  });
});

test('every day from 20:00 to 02:30 is asked of the box, said by a chip, and the chip takes it away', async () => {
  // Events still going are in any window they reached: the box's answers say which those are.
  const open = new Set<string>();
  const { user, sent } = renderSearch({
    path: '?range=7d',
    answer: (_url, body) => {
      for (const hit of (body as { items: EventHit[] }).items) {
        if (hit.event.end === null) open.add(hit.event.id);
      }
      return body;
    },
  });
  await loaded();
  await user.click(timeField());
  const hours = within(screen.getByRole('dialog', { name: 'Time' }));
  fireEvent.change(hours.getByLabelText('Hours each day: from'), { target: { value: '20:00' } });
  fireEvent.change(hours.getByLabelText('Hours each day: to'), { target: { value: '02:30' } });
  await user.click(hours.getByRole('button', { name: 'Show' }));
  await waitFor(() => {
    expect(last(sent).searchParams.get('timeOfDayFrom')).toBe('20:00');
  });
  expect(last(sent).searchParams.get('timeOfDayTo')).toBe('02:30');
  expect(window.location.hash).toContain('timeOfDayFrom=20%3A00&timeOfDayTo=02%3A30');
  // Every result is in the window, once the box's answer is shown (the box is in UTC here).
  await waitFor(() => {
    const minutes = results()
      .filter((item) => !open.has(item.dataset.eventId ?? ''))
      .map((item) => {
        const at = new Date(item.querySelector('time')?.getAttribute('datetime') ?? '');
        return at.getUTCHours() * 60 + at.getUTCMinutes();
      });
    expect(minutes.length).toBeGreaterThan(0);
    expect(minutes.filter((minute) => minute < 20 * 60 && minute > 2 * 60 + 30)).toEqual([]);
  });
  const chip = screen.getByRole('button', { name: /^Remove Every day, / });
  await user.click(chip);
  await waitFor(() => {
    expect(last(sent).searchParams.get('timeOfDayFrom')).toBeNull();
  });
});

test('days with hours are the evenings of those days into the next mornings', async () => {
  const { user, sent } = renderSearch();
  await loaded();
  await user.click(timeField());
  const menu = within(screen.getByRole('dialog', { name: 'Time' }));
  await user.click(menu.getByRole('button', { name: /October 20,/ }));
  await user.click(menu.getByRole('button', { name: /October 22,/ }));
  fireEvent.change(menu.getByLabelText('Hours each day: from'), { target: { value: '20:00' } });
  fireEvent.change(menu.getByLabelText('Hours each day: to'), { target: { value: '02:30' } });
  await user.click(menu.getByRole('button', { name: 'Show' }));
  // The box is in UTC here: the 20th at 20:00 to the 23rd at 02:30.
  await waitFor(() => {
    expect(last(sent).searchParams.get('from')).toBe('2026-10-20T20:00:00.000Z');
  });
  expect(last(sent).searchParams.get('to')).toBe('2026-10-23T02:30:00.000Z');
  expect(last(sent).searchParams.get('timeOfDayFrom')).toBe('20:00');
});

test('days are picked in the time menu: a from-day and a to-day search those whole days', async () => {
  const { user, sent } = renderSearch();
  await loaded();
  await user.click(timeField());
  const menu = screen.getByRole('dialog', { name: 'Time' });
  await user.click(within(menu).getByRole('button', { name: /October 20,/ }));
  await user.click(within(menu).getByRole('button', { name: /October 22,/ }));
  await user.click(within(menu).getByRole('button', { name: 'Show' }));
  await waitFor(() => {
    expect(last(sent).searchParams.get('from')).toBe('2026-10-20T00:00:00.000Z');
  });
  expect(last(sent).searchParams.get('to')).toBe('2026-10-23T00:00:00.000Z');
  expect(timeField()).toHaveTextContent(/^20 to 22 Oct$|^Oct 20 to 22$/);
  expect(window.location.hash).toContain('range=custom');
});

test('filters are kept in the address and the address restores them', async () => {
  // The test is of the address: a few results are enough, and a full page is slow to draw twice.
  const answer: Options['answer'] = (_url, body) => {
    const page = body as { items: unknown[] };
    return { ...page, items: page.items.slice(0, 5) };
  };
  const first = renderSearch({ answer });
  await loaded();
  await chooseTime('Yesterday', first.user);
  const sheet = await openFilters(first.user);
  // Every camera is ticked: clearing them all and ticking Gate shows the gate's alone.
  await first.user.click(within(sheet).getByRole('checkbox', { name: 'All cameras' }));
  await first.user.click(within(sheet).getByRole('checkbox', { name: 'Gate' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/events?show=all&range=yesterday&camera=gate');
  });
  first.unmount();

  const again = renderSearch({ path: '?tab=events&range=yesterday&camera=gate', answer });
  await loaded();
  expect(timeField()).toHaveTextContent('Yesterday');
  expect(screen.getByRole('button', { name: 'Remove Gate' })).toBeInTheDocument();
  expect(last(again.sent).searchParams.getAll('camera')).toEqual(['gate']);
  const { from, to } = Object.fromEntries(last(again.sent).searchParams);
  // Yesterday is the day before today in the zone of the box: here UTC.
  expect([from, to]).toEqual(['2026-10-23T00:00:00.000Z', '2026-10-24T00:00:00.000Z']);
  // Every result is the gate's.
  expect(results()).toHaveLength(5);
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
  // The title, then the count (TitleCount): "Results 1,000+", never "1,000+ results".
  const count = await screen.findByText('1,000+');
  expect(count).toHaveClass(cssClass(titleCountStyles, 'count'));
  expect(count.parentElement).toHaveTextContent(/^Results 1,000\+$/);
});

test('a result with no end is happening now and the others have a length', async () => {
  renderSearch({ path: '?range=30d&camera=gate' });
  await loaded();
  const text = results().map((item) => item.textContent);
  expect(text.some((row) => row.includes('Ongoing'))).toBe(true);
  expect(text.some((row) => /\d s(?!\w)/.test(row))).toBe(true);
});

test('a result says its kind, and the results are detections only', async () => {
  renderSearch({ path: '?range=30d' });
  await loaded();
  const rows = results();
  // The camera's detections carry no tag: the camera's name is on the result already.
  const person = rows.find((row) => row.textContent.includes('Person'));
  expect(person).not.toHaveTextContent('Camera');
  expect(person?.querySelector('[data-kind-icon="person"]')).not.toBeNull();
  // The camera's status reports and the server's own events are for Logs.
  for (const row of rows) {
    expect(row).not.toHaveTextContent(/CPU usage|Restart|SD card|Storage problem|The server/);
  }
});

test("Bullseye's detections carry the timeline's tinted glyph, and its plain motion none", async () => {
  const at = (ms: number) => new Date(NOW - ms).toISOString();
  renderSearch({
    path: '?camera=gate',
    answer: (_url, body) => {
      const page = body as { items: EventHit[] };
      const template = page.items[0];
      if (!template) return body;
      const hit = (id: string, source: string, kind: string, ago: number): EventHit => ({
        ...template,
        event: { ...template.event, id, source, kind, cameraId: 'gate', start: at(ago) },
      });
      return {
        ...page,
        items: [
          hit('ours', 'server_analytics', 'person', 1000),
          hit('motion', 'server_motion', 'motion', 2000),
          hit('camera', 'onvif_profile_m', 'person', 3000),
        ],
        total: { count: 3, more: false },
      };
    },
  });
  await loaded();
  const glyph = (id: string) =>
    results()
      .find((item) => item.dataset.eventId === id)
      ?.querySelector('[data-kind-icon]');
  expect(glyph('ours')).toHaveAttribute('data-fill', 'tinted');
  expect(glyph('ours')).toHaveAttribute('data-kind-icon', 'person');
  expect(glyph('camera')).toHaveAttribute('data-kind-icon', 'person');
  expect(glyph('camera')).toHaveAttribute('data-fill', 'filled');
  expect(glyph('motion')).toBeNull();
  expect(results().find((item) => item.dataset.eventId === 'ours')).toHaveTextContent(
    'Bullseye detections',
  );
});

test('an expired result is marked in the list and has no menu or picture', async () => {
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
  const camera = results()[0];
  expect(camera).toHaveTextContent('Footage expired');
  expect(within(camera as HTMLElement).queryByRole('button', { name: /^More for / })).toBeNull();
  // The dark tile alone: no picture, and none on its way.
  expect((camera as HTMLElement).querySelector('[data-still]')).toHaveAttribute(
    'data-still',
    'empty',
  );
  expect((camera as HTMLElement).querySelector('img')).toBeNull();
});

test('live only results are marked in the list and have no menu or picture', async () => {
  renderSearch({ as: 'live', path: '?range=30d' });
  await loaded();
  // Every result is a detection of the gate, the one camera this user sees.
  const rows = results();
  expect(rows.length).toBeGreaterThan(0);
  for (const row of rows) {
    expect(row).toHaveTextContent('Gate');
    expect(row).toHaveTextContent('Live view only');
    expect(within(row).queryByRole('button', { name: /^More for / })).toBeNull();
    expect(row.querySelector('[data-still]')).toHaveAttribute('data-still', 'empty');
    expect(row.querySelector('img')).toBeNull();
  }
});

/** The Search screen over the mock, with the search route answering `status` and `title` until told otherwise. */
function renderFailing(status: number, title: string) {
  const state = { failing: true };
  const box = createMockControlPlane(NOW);
  const api = createApiClient({
    fetch: (input, init) =>
      state.failing && input.includes('/search/events')
        ? Promise.resolve(
            new Response(JSON.stringify({ type: 'about:blank', title, status }), {
              status,
              headers: { 'Content-Type': 'application/problem+json' },
            }),
          )
        : box.fetch(input, init),
  });
  render(
    <ApiContext value={api}>
      <LiveSocketContext value={(url) => new FakeSocket(url)}>
        <Events area={area} path={eventsPathOf('')} />
      </LiveSocketContext>
    </ApiContext>,
  );
  return state;
}

test('the empty and the error states say what to do', async () => {
  const empty = renderSearch({ answer: () => ({ items: [], total: { count: 0, more: false } }) });
  expect(await screen.findByText('No events match')).toBeInTheDocument();
  expect(screen.getByText('Try a longer time range or fewer filters.')).toBeInTheDocument();
  expect(screen.getByText('Results').parentElement).toHaveTextContent(/^Results 0$/);
  empty.unmount();

  const state = renderFailing(500, 'The search is down');
  const user = userEvent.setup();
  const alert = await screen.findByRole('alert');
  await waitFor(() => {
    expect(alert).toHaveTextContent('Bullseye could not run this search.');
  });
  // The server's own words never reach the screen.
  expect(alert).not.toHaveTextContent('The search is down');
  state.failing = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  await loaded();
});

test.each([
  ['plate text', '?show=all&text=AB12', 'analysis.plates', 'Licence plates', 'plates'],
  ['a person', '?show=all&person=p-1', 'analysis.face_recognition', 'Face recognition', 'faces'],
])(
  'a search by %s whose module the box says is off names the module, with the way to its tab, never that the field is wrong',
  async (_asked, path, setting, name, module) => {
    // The page read the module as on; the box has it off since (switched off elsewhere), and answers module-off.
    const box = createMockControlPlane(
      NOW,
      module === 'faces' ? { catalogued: facesManifest.models } : {},
    );
    const api = createApiClient({
      fetch: (input, init) =>
        input.includes('/search/events')
          ? Promise.resolve(
              new Response(
                JSON.stringify({
                  type: PROBLEM_MODULE_OFF,
                  title: `${name} is off`,
                  status: 409,
                  detail: `Switch ${name} on for a camera to search by it.`,
                  module,
                  errors: [
                    {
                      path: path.includes('text') ? 'text' : 'person',
                      message: 'The condition needs its module switched on for a camera first.',
                    },
                  ],
                }),
                { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
              ),
            )
          : box.fetch(input, init),
    });
    // Faces are switched on per camera, plates for the box.
    const values = { [setting]: true };
    await (module === 'faces'
      ? api.updateCameraSettings('gate', { values })
      : api.updateSettings({ values }));
    render(
      <ApiContext value={api}>
        <LiveSocketContext value={(url) => new FakeSocket(url)}>
          <Events area={area} path={eventsPathOf(path)} />
        </LiveSocketContext>
      </ApiContext>,
    );

    // Drawn once the modules are read, for the module's name.
    await waitFor(() => {
      expect(screen.getByRole('alert')).toHaveTextContent(
        `${name} is off, so Bullseye cannot search by it.`,
      );
    });
    const alert = screen.getByRole('alert');
    expect(within(alert).getByRole('link', { name: `Switch ${name} on` })).toHaveAttribute(
      'href',
      `#/settings/intelligence/${module}`,
    );
    // Not the plate sentence, not the generic failure, and never the box's own words.
    expect(alert).not.toHaveTextContent(/cannot be searched|could not run|for a camera/);
    expect(screen.queryByRole('button', { name: /Clear the plate|Try again/ })).toBeNull();
  },
);

test('a server without the search route yet shows a calm note, not an error', async () => {
  renderFailing(404, 'The API route was not found');

  expect(await screen.findByText('Search is not available')).toBeInTheDocument();
  expect(screen.queryByRole('alert')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Try again' })).toBeNull();
});

test('a 404 for something else is still an error with a way to try again', async () => {
  renderFailing(404, 'The camera was not found');

  const alert = await screen.findByRole('alert');
  await waitFor(() => {
    expect(alert).toHaveTextContent('Bullseye could not run this search.');
  });
  expect(alert).not.toHaveTextContent('The camera was not found');
  expect(screen.getByRole('button', { name: 'Try again' })).toBeInTheDocument();
  expect(screen.queryByText('Search is not available')).toBeNull();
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

/** The count's number, as the line above the results says it. */
const countOf = () =>
  Number((screen.getByText(COUNT).parentElement?.textContent ?? '').replace(/\D/g, ''));
const resultIds = () => results().map((item) => item.dataset.eventId);
const settle = () =>
  act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 50));
  });

/**
 * A server that also holds the events of `held` once they are pushed there: the newest page
 * answers them on top, as hits drawn like the page's first one, and counts them.
 */
function holding(held: BoxEventModel[]) {
  return (url: URL, body: unknown) => {
    const page = body as { items: EventHit[]; total?: { count: number; more: boolean } };
    const template = page.items[0];
    if (url.searchParams.get('before') !== null || held.length === 0 || !template) return body;
    const items = [...held.map((event) => ({ ...template, event })), ...page.items].sort(
      (a, b) => Date.parse(b.event.start) - Date.parse(a.event.start),
    );
    return {
      ...page,
      items: items.slice(0, page.items.length),
      ...(page.total ? { total: { ...page.total, count: page.total.count + held.length } } : {}),
    };
  };
}

test('an event that arrives after the search comes into the list by itself, at the top, and the count follows', async () => {
  const server: BoxEventModel[] = [];
  const { sent, sockets } = renderSearch({ path: '?camera=gate', answer: holding(server) });
  await loaded();
  expect(sockets).toHaveLength(1);
  const count = countOf();
  const known = results().length;
  expect(known).toBeGreaterThan(0);
  // The first page shows as it is: nothing on it plays an arrival.
  expect(document.querySelector('[data-fresh]')).toBeNull();
  const before = sent.length;

  const first = arriving('late-1', { start: new Date(NOW - 20).toISOString() });
  const second = arriving('late-2', { start: new Date(NOW - 10).toISOString() });
  server.push(first, second);
  say(sockets[0], first);
  say(sockets[0], first);
  say(sockets[0], second);
  // Another camera, and a start before the range: not for this search.
  say(sockets[0], arriving('other-camera', { cameraId: 'yard' }));
  say(sockets[0], arriving('too-old', { start: new Date(NOW - 3 * 86_400_000).toISOString() }));

  await waitFor(() => {
    expect(resultIds().slice(0, 2)).toEqual(['late-2', 'late-1']);
  });
  expect(results()).toHaveLength(known + 2);
  expect(countOf()).toBe(count + 2);
  expect(
    [...document.querySelectorAll<HTMLElement>('[data-fresh]')].map((item) => item.dataset.eventId),
  ).toEqual(['late-2', 'late-1']);
  // The newest page is asked again (once, and once more for what came while it was on the way),
  // never a reload: there is no button to press, and the pages already loaded stay.
  const asked = sent.slice(before);
  expect(asked.length).toBeGreaterThanOrEqual(1);
  expect(asked.length).toBeLessThanOrEqual(2);
  for (const url of asked) {
    expect(url.searchParams.get('before')).toBeNull();
    expect(url.searchParams.getAll('camera')).toEqual(['gate']);
  }
  expect(screen.queryByRole('button', { name: /new results?/ })).toBeNull();
});

test('an event the server does not return is never shown, and is asked about once', async () => {
  const { sent, sockets } = renderSearch({ path: '?camera=gate' });
  await loaded();
  const known = results().length;
  const before = sent.length;

  // The socket says it, but the server holds it back: what the person may see is its decision.
  say(sockets[0], arriving('withheld'));
  await waitFor(() => {
    expect(sent.length).toBe(before + 1);
  });
  await settle();
  expect(sent.length).toBe(before + 1);
  expect(results()).toHaveLength(known);
  expect(resultIds()).not.toContain('withheld');
});

test('the server events and a camera status report never ask for the newest page again, and a new camera alarm does', async () => {
  const server: BoxEventModel[] = [];
  const { sent, sockets } = renderSearch({ path: '?camera=gate', answer: holding(server) });
  await loaded();
  const before = sent.length;

  say(sockets[0], arriving('offline', { source: 'system', kind: 'camera_offline' }));
  say(
    sockets[0],
    arriving('cpu', { source: 'onvif_profile_t', kind: 'vendor.Monitoring/ProcessorUsage' }),
  );
  // A status topic the server has not classed yet: a camera's own topic is status until it says otherwise.
  say(
    sockets[0],
    arriving('unclassed', { source: 'onvif_profile_t', kind: 'vendor.Monitoring/Fresh/Topic' }),
  );
  await settle();
  expect(sent.length).toBe(before);

  const motion = arriving('motion-now', {
    source: 'onvif_profile_t',
    kind: 'motion',
    start: new Date(NOW - 10).toISOString(),
  });
  server.push(motion);
  say(sockets[0], motion);
  await waitFor(() => {
    expect(resultIds()[0]).toBe('motion-now');
  });
  expect(sent.length).toBe(before + 1);
});

test('a new event with no match for the filters does not ask for the newest page again', async () => {
  const { sent, sockets } = renderSearch({ path: '?type=onvif_profile_t.motion' });
  await loaded();
  const before = sent.length;
  say(sockets[0], arriving('person-now'));
  await settle();
  expect(sent.length).toBe(before);
  say(sockets[0], arriving('motion-now', { source: 'onvif_profile_t', kind: 'motion' }));
  await waitFor(() => {
    expect(sent.length).toBe(before + 1);
  });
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

/** The first result with a camera and footage, as the button that opens it. */
function firstPlayable() {
  const row = results().find(
    (item) =>
      !item.textContent.includes('Footage expired') && !item.textContent.includes('Live view only'),
  );
  if (!row) throw new Error('no result with footage');
  return {
    row,
    open: within(row)
      .getAllByRole('button')
      .find(
        (button) => button.getAttribute('aria-label')?.startsWith('More for') !== true,
      ) as HTMLElement,
    start: Date.parse(row.querySelector('time')?.getAttribute('datetime') ?? ''),
  };
}

test('quick play starts the lead-in (two seconds) before the event, inside the five-second pre-roll, and open in timeline goes to the one camera view at that moment', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  const { user } = renderSearch({ path: '?camera=gate' });
  await loaded();
  const { open, start } = firstPlayable();

  await user.click(open);
  const dialog = await screen.findByRole('dialog', { name: 'Gate' });
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(start - 2000);
  });
  expect(within(dialog).getByRole('button', { name: 'Pause' })).toBeEnabled();
  expect(within(dialog).getByRole('button', { name: 'Previous frame' })).toBeEnabled();
  expect(within(dialog).getByRole('slider', { name: 'Position in the clip' })).toBeVisible();
  const link = within(dialog).getByRole('link', { name: 'Open in timeline' });
  const target = `#/live/gate?at=${String(start - 2000)}`;
  expect(link).toHaveAttribute('href', target);

  await user.click(link);
  expect(window.location.hash).toBe(target);
  expect(stop).not.toHaveBeenCalled();
});

test('closing the player stops it and lets it go', async () => {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  const { user } = renderSearch({ path: '?camera=gate' });
  await loaded();
  await user.click(firstPlayable().open);
  const dialog = await screen.findByRole('dialog', { name: 'Gate' });

  await user.click(within(dialog).getByRole('button', { name: 'Close' }));
  expect(screen.queryByRole('dialog')).toBeNull();
  expect(stop).toHaveBeenCalled();
});

test('the more menu of a row opens it in the timeline', async () => {
  const { user } = renderSearch({ path: '?camera=gate' });
  await loaded();
  const { row, start } = firstPlayable();
  // Each button says which result it is for, so a list of them is not fifty identical names.
  const names = screen
    .getAllByRole('button', { name: /^More for / })
    .map((button) => button.getAttribute('aria-label'));
  expect(names.length).toBeGreaterThan(1);
  expect(new Set(names).size).toBe(names.length);
  expect(names[0]).toMatch(/^More for [A-Za-z ()]+, Gate at \d{1,2}:\d{2}:\d{2} [AP]M$/);
  const more = within(row).getByRole('button', { name: /^More for / });
  await user.click(more);
  expect(
    within(row).getByRole('menu', { name: more.getAttribute('aria-label') ?? '' }),
  ).toBeVisible();
  expect(within(row).getByRole('menuitem', { name: 'Open in timeline' })).toHaveAttribute(
    'href',
    `#/live/gate?at=${String(start - 2000)}`,
  );
});

test('an expired result offers no play and says why', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  const { user } = renderSearch({
    answer: (_url, body) => {
      const page = body as { items: { footage: string; event: { cameraId: string | null } }[] };
      return {
        ...page,
        items: page.items.map((hit) =>
          hit.event.cameraId === null ? hit : { ...hit, footage: 'expired' },
        ),
      };
    },
  });
  await loaded();
  const row = results().find((item) => item.textContent.includes('Footage expired')) as HTMLElement;
  await user.click(within(row).getByRole('button'));

  const dialog = await screen.findByRole('dialog');
  expect(
    within(dialog).getByText('The footage of this event was deleted by the retention policy.'),
  ).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Play' })).toBeDisabled();
  expect(within(dialog).queryByRole('link', { name: 'Open in timeline' })).toBeNull();
  expect(seek).not.toHaveBeenCalled();
});

test("a live only user sees their camera's events with no play and a go to live link", async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  const { user } = renderSearch({ as: 'live' });
  await loaded();
  const row = results().find((item) => item.textContent.includes('Live view only')) as HTMLElement;
  await user.click(within(row).getByRole('button'));

  const dialog = await screen.findByRole('dialog', { name: 'Gate' });
  expect(within(dialog).getByText('Live view only for this camera.')).toBeInTheDocument();
  expect(within(dialog).getByRole('button', { name: 'Play' })).toBeDisabled();
  expect(within(dialog).getByRole('link', { name: 'Go to live' })).toHaveAttribute(
    'href',
    '#/live/gate',
  );
  expect(seek).not.toHaveBeenCalled();
});

test('the last results stay, dimmed and busy, while a new search loads, and are swapped when it lands', async () => {
  let release: () => void = () => undefined;
  let holding = false;
  const { user } = renderSearch({
    hold: () => {
      if (!holding) return null;
      return new Promise<void>((resolve) => {
        release = resolve;
      });
    },
  });
  await loaded();
  const before = results().length;
  const countBefore = (await loaded()).textContent;
  expect(before).toBeGreaterThan(0);
  expect(document.querySelector('[aria-busy="true"]')).toBeNull();

  holding = true;
  await chooseTime('Last hour', user);
  await waitFor(() => {
    expect(document.querySelector('[aria-busy="true"]')).not.toBeNull();
  });
  // Nothing is blanked: the old rows are there, and no "Searching…" replaces them.
  expect(results()).toHaveLength(before);
  expect(screen.queryByText('Searching…')).toBeNull();

  holding = false;
  act(() => {
    release();
  });
  await waitFor(() => {
    expect(document.querySelector('[aria-busy="true"]')).toBeNull();
  });
  // The count is the new search's, not the old one's.
  expect((await loaded()).textContent).not.toBe(countBefore);
});

test('on a wide screen the filters sit beside the cards and each card names its kind', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('min-width: 1024px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  try {
    renderSearch({ path: '?camera=gate' });
    await loaded();
    expect(screen.getByRole('region', { name: 'Event filters' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Filters/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /^Saved filter/ })).toBeNull();
    const card = results().find((item) => item.textContent.includes('Person'));
    expect(card).toBeDefined();
    // A visible word beside the glyph, and the same facts in words for a screen reader.
    const word = (card as HTMLElement).querySelector(`.${cssClass(searchStyles, 'cardKindWord')}`);
    expect(word).toHaveTextContent('Person');
    expect((card as HTMLElement).querySelector('.sr-only')).toHaveTextContent(
      /^Gate at [^.]+\. Person\. \d+ s/,
    );
  } finally {
    vi.unstubAllGlobals();
  }
});

test('every card with a picture shows its time in the same chip, marked when it is of another moment', async () => {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('min-width: 1024px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
  vi.stubGlobal(
    'URL',
    Object.assign(URL, { createObjectURL: () => 'blob:still', revokeObjectURL: () => undefined }),
  );
  // Every other picture is of a keyframe far from the moment asked; the rest say none.
  let asked = 0;
  const stills = new StillLoader({
    fetch: () => {
      asked += 1;
      const headers: Record<string, string> = asked % 2 === 0 ? { [STILL_AT_HEADER]: '0' } : {};
      return Promise.resolve({
        status: 200,
        headers: { get: (name: string) => headers[name] ?? null },
        blob: () => Promise.resolve(new Blob(['jpeg'])),
      });
    },
  });
  try {
    renderSearch({ path: '?camera=gate', stills });
    await loaded();
    await waitFor(() => {
      expect(document.querySelectorAll('[data-still="picture"]').length).toBeGreaterThan(1);
    });
    await waitFor(() => {
      expect(document.querySelector('[data-still="loading"]')).toBeNull();
    });
    const pictures = [...document.querySelectorAll('[data-still="picture"]')];
    for (const picture of pictures) {
      const chip = picture.querySelector('[data-still-caption]');
      expect(chip).not.toBeNull();
      expect(chip).toHaveAttribute(
        'title',
        expect.stringMatching(/^Picture from \d{1,2}:\d{2}:\d{2}/),
      );
    }
    // Both kinds of picture are here: the same chip, the off one with its mark and its words.
    const off = pictures.filter((picture) => picture.querySelector('[data-still-off]'));
    expect(off.length).toBeGreaterThan(0);
    expect(off.length).toBeLessThan(pictures.length);
    for (const picture of off) {
      expect(picture.querySelector('[data-still-caption]')).toHaveAttribute(
        'title',
        expect.stringMatching(/ sec (before|after) the event$/),
      );
    }
  } finally {
    vi.unstubAllGlobals();
  }
});

// ---------- The event player ----------

/**
 * Opens the first result with footage of Gate in the player, with the player's seek and stop
 * stubbed. It plays from the lead-in (2 s, the built-in) before the event, inside the window,
 * which starts at the camera's pre-roll (5 s).
 */
async function openPlayer(options: Options = {}) {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'previewSeek').mockResolvedValue(undefined);
  vi.spyOn(RecordedPlayer.prototype, 'stop').mockImplementation(() => undefined);
  const rendered = renderSearch({ path: '?camera=gate', ...options });
  await loaded();
  const first = firstPlayable();
  await rendered.user.click(first.open);
  const dialog = await screen.findByRole('dialog', { name: 'Gate' });
  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(first.start - 2000);
  });
  return { ...rendered, ...first, seek, dialog };
}

test('the scrub bar is a slider over the clip window that the arrows, shift, home and end move', async () => {
  const { dialog, start, seek, user } = await openPlayer();
  const slider = within(dialog).getByRole('slider', { name: 'Position in the clip' });
  const from = start - 5000;
  const at = start - 2000;
  expect(slider).toHaveAttribute('aria-valuemin', String(from));
  expect(slider).toHaveAttribute('aria-valuenow', String(at));

  slider.focus();
  await user.keyboard('{ArrowRight}');
  expect(seek).toHaveBeenLastCalledWith(at + 1000);
  expect(slider).toHaveAttribute('aria-valuenow', String(at + 1000));
  await user.keyboard('{Shift>}{ArrowRight}{/Shift}');
  expect(seek).toHaveBeenLastCalledWith(at + 11_000);
  await user.keyboard('{ArrowLeft}');
  expect(seek).toHaveBeenLastCalledWith(at + 10_000);
  await user.keyboard('{End}');
  expect(seek).toHaveBeenLastCalledWith(Number(slider.getAttribute('aria-valuemax')));
  await user.keyboard('{Home}');
  expect(seek).toHaveBeenLastCalledWith(from);
});

test('Home goes back to the start of the clip, the pre-roll before the event: there is no start button', async () => {
  const { dialog, start, seek, user } = await openPlayer();
  expect(within(dialog).queryByRole('button', { name: "Go to the event's start" })).toBeNull();

  await user.click(within(dialog).getByRole('button', { name: 'Next frame' }));
  await user.keyboard('{Home}');

  expect(seek).toHaveBeenLastCalledWith(start - 5000);
});

test('a frame step pauses and moves one frame of the main stream, by the keys too', async () => {
  const { dialog, start, seek, user, box } = await openPlayer();
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const devices = await createApiClient({ fetch: box.fetch }).listDevices();
  const fps = devices
    .find((device) => device.id === 'gate')
    ?.streams.find((stream) => stream.role === 'main')?.frameRate;
  const frame = fps ? 1000 / fps : 40;
  const at = start - 2000;

  await user.click(within(dialog).getByRole('button', { name: 'Next frame' }));
  expect(pause).toHaveBeenCalled();
  expect(seek).toHaveBeenLastCalledWith(at + frame);

  await user.keyboard(',');
  expect(seek).toHaveBeenLastCalledWith(at);
  await user.keyboard('.');
  expect(seek).toHaveBeenLastCalledWith(at + frame);
});

test('the speed is remembered by the browser and set on the next player', async () => {
  window.localStorage.removeItem('bullseye.search.speed');
  const setRate = vi.spyOn(RecordedPlayer.prototype, 'setRate');
  const { dialog, user } = await openPlayer();

  await user.click(within(dialog).getByRole('button', { name: 'Playback speed, 1×' }));
  await user.click(
    within(screen.getByRole('menu', { name: 'Playback speed' })).getByRole('menuitemradio', {
      name: '2×',
    }),
  );

  expect(setRate).toHaveBeenLastCalledWith(2);
  expect(window.localStorage.getItem('bullseye.search.speed')).toBe('2');
  await user.click(within(dialog).getByRole('button', { name: 'Close' }));
  setRate.mockClear();
  await user.click(firstPlayable().open);
  const again = await screen.findByRole('dialog', { name: 'Gate' });
  expect(within(again).getByRole('button', { name: 'Playback speed, 2×' })).toHaveTextContent('2×');
  await waitFor(() => {
    expect(setRate).toHaveBeenCalledWith(2);
  });
  window.localStorage.removeItem('bullseye.search.speed');
});

test('previous and next go through the result list, older and newer, by the brackets too', async () => {
  const { dialog, row, user } = await openPlayer();
  const rows = results();
  const older = rows[rows.indexOf(row) + 1];
  if (!older) throw new Error('no older result');
  const olderAt = `#/live/gate?at=${String(Date.parse(older.querySelector('time')?.getAttribute('datetime') ?? '') - 2000)}`;
  const link = () =>
    within(screen.getByRole('dialog')).queryByRole('link', { name: 'Open in timeline' });
  const first = link()?.getAttribute('href');

  await user.click(within(dialog).getByRole('button', { name: 'Previous event' }));
  await waitFor(() => {
    expect(link()?.getAttribute('href')).toBe(olderAt);
  });

  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Next event' }));
  await waitFor(() => {
    expect(link()?.getAttribute('href')).toBe(first);
  });

  within(screen.getByRole('dialog')).getByRole('button', { name: 'Previous frame' }).focus();
  await user.keyboard('[[');
  await waitFor(() => {
    expect(link()?.getAttribute('href')).toBe(olderAt);
  });
  within(screen.getByRole('dialog')).getByRole('button', { name: 'Previous frame' }).focus();
  await user.keyboard(']');
  await waitFor(() => {
    expect(link()?.getAttribute('href')).toBe(first);
  });
});

test('download asks for the clip window as an mp4, is busy meanwhile and saves the file the server named', async () => {
  let release: (response: Response) => void = () => undefined;
  const asked: URL[] = [];
  const created = vi.fn(() => 'blob:clip');
  Object.assign(URL, { createObjectURL: created, revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { dialog, start, user } = await openPlayer({
    clip: (url) => {
      asked.push(url);
      return new Promise((resolve) => {
        release = resolve;
      });
    },
  });

  await user.click(within(dialog).getByRole('button', { name: 'Download clip' }));

  const busy = within(dialog).getByRole('button', { name: 'Download clip' });
  expect(busy).toHaveAttribute('aria-busy', 'true');
  const url = asked.at(-1);
  expect(url?.pathname).toBe('/api/v1/devices/gate/clip');
  expect(Date.parse(url?.searchParams.get('from') ?? '')).toBe(start - 5000);
  expect(Date.parse(url?.searchParams.get('to') ?? '')).toBeGreaterThan(start);
  release(
    new Response(new Uint8Array([0, 0, 0, 8]), {
      status: 200,
      headers: { 'Content-Disposition': 'attachment; filename="gate-2026-10-24-115500.mp4"' },
    }),
  );
  await waitFor(() => {
    expect(click).toHaveBeenCalled();
  });
  const saved = click.mock.contexts.at(-1) as HTMLAnchorElement;
  expect(saved.download).toBe('gate-2026-10-24-115500.mp4');
  expect(created).toHaveBeenCalled();
  expect(within(dialog).getByRole('button', { name: 'Download clip' })).toBeEnabled();
});

test('a refused download says why', async () => {
  const { dialog, user } = await openPlayer({
    clip: () =>
      Promise.resolve(
        new Response(JSON.stringify({ title: 'Refused', status: 403 }), {
          status: 403,
          headers: { 'Content-Type': 'application/problem+json' },
        }),
      ),
  });

  await user.click(within(dialog).getByRole('button', { name: 'Download clip' }));

  expect(
    await within(dialog).findByText('You may not download footage of this camera.'),
  ).toBeInTheDocument();
});

test('expired footage has no download and the tooltip says why', async () => {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockResolvedValue(undefined);
  const { user } = renderSearch({
    answer: (_url, body) => {
      const page = body as { items: { footage: string; event: { cameraId: string | null } }[] };
      return {
        ...page,
        items: page.items.map((hit) =>
          hit.event.cameraId === null ? hit : { ...hit, footage: 'expired' },
        ),
      };
    },
  });
  await loaded();
  const row = results().find((item) => item.textContent.includes('Footage expired')) as HTMLElement;
  await user.click(within(row).getByRole('button'));

  const dialog = await screen.findByRole('dialog');
  const download = within(dialog).getByRole('button', { name: 'Download clip' });
  expect(download).toBeDisabled();
  expect(download.parentElement).toHaveAttribute(
    'title',
    'The footage of this event was deleted by the retention policy.',
  );
});

test('a clip window over thirty minutes has no download and points to a case', async () => {
  const { dialog } = await openPlayer({
    answer: (_url, body) => {
      const page = body as { items: { event: { start: string; end: string | null } }[] };
      return {
        ...page,
        // Forty minutes long and over an hour ago, so that now does not cut the window short.
        items: page.items.map((hit) => {
          const start = Date.parse(hit.event.start) - 2 * 3_600_000;
          return {
            ...hit,
            event: {
              ...hit.event,
              start: new Date(start).toISOString(),
              end: new Date(start + 40 * 60_000).toISOString(),
            },
          };
        }),
      };
    },
  });

  const download = within(dialog).getByRole('button', { name: 'Download clip' });
  expect(download).toBeDisabled();
  expect(download.parentElement?.getAttribute('title')).toMatch(/at most 30 minutes.*case/);
});

test('a download under way is abandoned when the player closes or moves on, and nothing is saved', async () => {
  const signals: AbortSignal[] = [];
  const releases: ((response: Response) => void)[] = [];
  Object.assign(URL, { createObjectURL: vi.fn(() => 'blob:clip'), revokeObjectURL: vi.fn() });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
  const { dialog, user } = await openPlayer({
    clip: (_url, init) => {
      if (init?.signal) signals.push(init.signal);
      return new Promise((resolve) => {
        releases.push(resolve);
      });
    },
  });
  const file = () =>
    new Response(new Uint8Array([0, 0, 0, 8]), {
      status: 200,
      headers: { 'Content-Disposition': 'attachment; filename="gate.mp4"' },
    });

  // Moving to the previous event abandons the first download.
  await user.click(within(dialog).getByRole('button', { name: 'Download clip' }));
  await user.click(within(dialog).getByRole('button', { name: 'Previous event' }));
  expect(signals[0]?.aborted).toBe(true);
  expect(
    within(screen.getByRole('dialog')).getByRole('button', { name: 'Download clip' }),
  ).toBeEnabled();

  // Closing the player abandons the second.
  await user.click(
    within(screen.getByRole('dialog')).getByRole('button', { name: 'Download clip' }),
  );
  await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Close' }));
  expect(signals[1]?.aborted).toBe(true);

  for (const release of releases) release(file());
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(click).not.toHaveBeenCalled();
});

test('While the first results are on their way, skeleton results stand where they will be and the search says it is searching', async () => {
  let release: () => void = () => undefined;
  let held = false;
  renderSearch({
    hold: () => {
      if (held) return null;
      held = true;
      return new Promise<void>((resolve) => {
        release = resolve;
      });
    },
  });

  const group = await screen.findByTestId('skeleton-group');
  expect(group).toHaveAttribute('aria-busy', 'true');
  expect(group).toHaveAccessibleName('Results');
  expect(within(group).queryByRole('status')).toBeNull();
  expect(within(group).getAllByTestId('skeleton-bone').length).toBeGreaterThan(8);

  act(() => {
    release();
  });
  await loaded();
  expect(screen.queryByTestId('skeleton-group')).toBeNull();
});
