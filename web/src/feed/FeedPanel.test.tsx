import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiContext } from '../api/context';
import { MeContext } from '../api/permissions';
import type { Me, SavedFilter } from '../api/types';
import { ZoneClock } from '../screens/zoneClock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { FAKE_FILTERS, FAKE_NOW, fakeFeedBox } from './feedFakeBox';
import { readFeedChoice, rememberFeedChoice } from './feedChoice';
import { FeedPanel } from './FeedPanel';
import { useFeedState } from './useFeedState';

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(FAKE_NOW);
  window.localStorage.clear();
});

afterEach(() => {
  vi.useRealTimers();
});

const clock = new ZoneClock('UTC', { clockFormat: '24h', dateFormat: 'dmy' });

const me = (id: string): Me =>
  ({
    id,
    name: id,
    email: null,
    isAdmin: false,
    permissions: [],
    mustChangePassword: false,
  }) as unknown as Me;

const CAMERAS = [
  { id: 'gate', name: 'Gate' },
  { id: 'yard', name: 'Yard' },
  { id: 'door', name: 'Door' },
];

function Harness({ cameras }: { cameras: readonly { id: string; name: string }[] }) {
  // As the scroller does: one camera's feed is told its camera, the grid's is not.
  const state = useFeedState(true, null, cameras.length === 1 ? (cameras[0]?.id ?? null) : null);
  return (
    <FeedPanel
      state={state}
      cameraIds={cameras.map((camera) => camera.id)}
      {...(cameras.length === 1 ? { emptyCamera: cameras[0]?.name ?? '' } : {})}
      cameraName={cameras.length === 1 ? (cameras[0]?.name ?? '') : (id) => id ?? ''}
      clock={clock}
      leadInMs={0}
      onPlay={vi.fn()}
      now={FAKE_NOW}
      day={null}
      enabled
    />
  );
}

function show(box: ReturnType<typeof fakeFeedBox>, user = 'u1', cameras = CAMERAS.slice(0, 1)) {
  return render(
    <ApiContext value={box.api}>
      <MeContext value={me(user)}>
        <LiveSocketContext value={fakeSockets().create}>
          <Harness cameras={cameras} />
        </LiveSocketContext>
      </MeContext>
    </ApiContext>,
  );
}

// The panel's picker is the phone's: All | Detections, then the saved filters' menu.
const segments = () => screen.getByRole('radiogroup', { name: 'Show' });
const savedButton = () => screen.getByRole('button', { name: /^Saved filter/ });

async function choose(label: string) {
  if (label === 'All events' || label === 'Detections') {
    await userEvent.click(
      within(segments()).getByRole('radio', { name: label === 'All events' ? 'All' : label }),
    );
    return;
  }
  await userEvent.click(savedButton());
  await userEvent.click(await screen.findByRole('menuitemradio', { name: label }));
}

/** The segments' words, then the saved filters in the menu (None left out); the menu is closed again. */
async function pickerNames(): Promise<string[]> {
  const words = within(segments())
    .getAllByRole('radio')
    .map((radio) => radio.closest('label')?.textContent ?? '');
  await userEvent.click(savedButton());
  const saved = (await screen.findAllByRole('menuitemradio'))
    .map((item) => item.textContent)
    .filter((name) => name !== 'None');
  await userEvent.click(savedButton());
  return [...words, ...saved];
}

test('the feed opens on detections and remembers the choice per user', async () => {
  const box = fakeFeedBox();
  const first = show(box);
  await screen.findByRole('list', { name: 'Detections' });
  expect(box.feedAsks()[0]?.query.get('show')).toBe('detections');
  await choose('All events');
  await screen.findByRole('list', { name: 'All events' });
  first.unmount();

  // The same user again: All events. Another user on this browser: Detections, the default.
  show(box, 'u1').unmount();
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  show(box, 'u2');
  await screen.findByRole('list', { name: 'Detections' });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
});

test('the picker lists System, then Mine, then Shared, as the events page does', async () => {
  show(fakeFeedBox());
  await screen.findByRole('list', { name: 'Detections' });
  await waitFor(async () => {
    expect(await pickerNames()).toEqual(['All', 'Detections', 'My cars', 'Front door people']);
  });
});

test('a saved filter reads the feed under it: every event that passes it', async () => {
  const box = fakeFeedBox();
  show(box);
  await screen.findByRole('list', { name: 'Detections' });
  await choose('My cars');
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('filter')).toBe('mine');
  });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  const list = await screen.findByRole('list', { name: 'All events' });
  expect(within(list).getAllByTestId('feed-row')).toHaveLength(1);
});

test('detections never shows motion or system events', async () => {
  const box = fakeFeedBox();
  show(box);
  const list = await screen.findByRole('list', { name: 'Detections' });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
  expect(within(list).getAllByTestId('feed-row')).toHaveLength(2);
  expect(within(list).queryByText('Motion')).toBeNull();
  await choose('All events');
  const all = await screen.findByRole('list', { name: 'All events' });
  expect(within(all).getAllByTestId('feed-row')).toHaveLength(3);
});

test('the feed has no filter sheet of its own: it shows the saved filter chosen', async () => {
  show(fakeFeedBox(), 'u1', CAMERAS);
  await screen.findByRole('list', { name: 'Detections' });
  expect(screen.queryByRole('button', { name: /^Filter/ })).toBeNull();
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('the picker draws the groups: the segments, then Mine and Shared apart in the menu', async () => {
  show(fakeFeedBox());
  await screen.findByRole('list', { name: 'Detections' });
  await userEvent.click(savedButton());
  const menu = await screen.findByRole('menu', { name: 'Saved filters' });
  // None, a hairline, My cars (Mine), a hairline, Front door people (Shared).
  expect(
    Array.from(menu.children).map((row) =>
      row.getAttribute('role') === 'separator' ? '|' : row.textContent,
    ),
  ).toEqual(['None', '|', 'My cars', '|', 'Front door people']);
});

test('an empty list names the filter and offers all events', async () => {
  const quiet = {
    ...(FAKE_FILTERS[3] as SavedFilter),
    id: 'quiet',
    name: 'Dune',
  };
  const box = fakeFeedBox({ filters: [...FAKE_FILTERS, quiet] });
  show(box);
  await screen.findByRole('list', { name: 'Detections' });
  await choose('Dune');
  const empty = await screen.findByTestId('empty-state');
  expect(empty).toHaveTextContent('Nothing from Dune yet');
  expect(empty).not.toHaveTextContent(/Loading|\./);
  await userEvent.click(within(empty).getByRole('button', { name: 'Show all events' }));
  await screen.findByRole('list', { name: 'All events' });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('all');
  expect(box.feedAsks().at(-1)?.query.get('filter')).toBeNull();
});

/** Filters scoped by camera, every form: some cameras, all except, and the places' OR groups. */
const scoped = (id: string, name: string, all: NonNullable<SavedFilter['conditions']>['all']) => ({
  ...(FAKE_FILTERS[3] as SavedFilter),
  id,
  name,
  conditions: { version: 1, all },
});
const SCOPED: SavedFilter[] = [
  ...FAKE_FILTERS,
  scoped('yard-only', 'Yard only', [{ kind: 'camera', include: ['yard'], leaveOut: [] }]),
  scoped('not-gate', 'Not the gate', [{ kind: 'camera', include: [], leaveOut: ['gate'] }]),
  scoped('gate-zones', 'Gate path', [
    {
      kind: 'any_of',
      groups: [
        [{ kind: 'camera', include: ['yard'], leaveOut: [] }],
        [
          { kind: 'camera', include: ['gate'], leaveOut: [] },
          { kind: 'zone', include: [{ id: 'path' }], leaveOut: [] },
        ],
      ],
    },
  ]),
  scoped('gate-quiet', 'Gate at night', [{ kind: 'camera', include: ['gate'], leaveOut: [] }]),
];

test("one camera's picker lists only the filters that include it, an empty one too", async () => {
  show(fakeFeedBox({ filters: SCOPED }));
  await screen.findByRole('list', { name: 'Detections' });
  await waitFor(async () => {
    expect(await pickerNames()).toEqual([
      'All',
      'Detections',
      'My cars',
      'Gate path',
      'Gate at night',
      'Front door people',
    ]);
  });
});

test('a remembered filter that leaves the camera out shows detections there, and stays remembered', async () => {
  const box = fakeFeedBox({ filters: SCOPED });
  rememberFeedChoice('u1', 'filter:yard-only');
  show(box);
  await screen.findByRole('list', { name: 'Detections' });
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
  });
  expect(box.feedAsks().at(-1)?.query.get('filter')).toBeNull();
  expect(within(segments()).getByRole('radio', { name: 'Detections' })).toBeChecked();
  expect(savedButton()).toHaveTextContent(/^Filters$/);
  expect(readFeedChoice('u1')).toBe('filter:yard-only');
});

test("the grid's feed lists every filter and shows the remembered one as it is", async () => {
  const box = fakeFeedBox({ filters: SCOPED });
  rememberFeedChoice('u1', 'filter:yard-only');
  show(box, 'u1', CAMERAS);
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('filter')).toBe('yard-only');
  });
  expect(await pickerNames()).toEqual(
    expect.arrayContaining(['Yard only', 'Not the gate', 'Gate path']),
  );
});

test("choosing a list in one camera's feed remembers it as before", async () => {
  show(fakeFeedBox({ filters: SCOPED }));
  await screen.findByRole('list', { name: 'Detections' });
  await choose('Gate at night');
  expect(readFeedChoice('u1')).toBe('filter:gate-quiet');
});

// The owner's Dune detection (2026-11-25): the grid's feed and one camera's feed, mounted
// together as Live mounts them, show one choice. A choice made in one is in the other at once.
test("a choice made in the grid's feed is in one camera's feed mounted beside it, without a remount", async () => {
  const box = fakeFeedBox();
  render(
    <ApiContext value={box.api}>
      <MeContext value={me('u1')}>
        <LiveSocketContext value={fakeSockets().create}>
          <Harness cameras={CAMERAS} />
          <Harness cameras={CAMERAS.slice(0, 1)} />
        </LiveSocketContext>
      </MeContext>
    </ApiContext>,
  );
  expect(await screen.findAllByRole('list', { name: 'Detections' })).toHaveLength(2);
  const [grid] = screen.getAllByRole('radiogroup', { name: 'Show' });
  if (grid === undefined) throw new Error('no picker');

  await userEvent.click(within(grid).getByRole('radio', { name: 'All' }));

  expect(await screen.findAllByRole('list', { name: 'All events' })).toHaveLength(2);
  for (const one of screen.getAllByRole('radiogroup', { name: 'Show' })) {
    expect(within(one).getByRole('radio', { name: 'All' })).toBeChecked();
  }
});
