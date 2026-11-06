import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiContext } from '../api/context';
import { MeContext } from '../api/permissions';
import type { Me } from '../api/types';
import { ZoneClock } from '../screens/zoneClock';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { FAKE_NOW, fakeFeedBox } from './feedFakeBox';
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
  const state = useFeedState(true);
  return (
    <FeedPanel
      state={state}
      cameraIds={cameras.map((camera) => camera.id)}
      sheetCameras={cameras}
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

const picker = () => screen.getByRole('combobox', { name: 'Show' });

async function choose(label: string) {
  await userEvent.click(picker());
  await userEvent.click(await screen.findByRole('option', { name: label }));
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

test('the picker lists all events, detections, then my filters, as the events page does', async () => {
  show(fakeFeedBox());
  await screen.findByRole('list', { name: 'Detections' });
  await userEvent.click(picker());
  await waitFor(async () => {
    const names = (await screen.findAllByRole('option')).map((option) => option.textContent);
    expect(names).toEqual(['All events', 'Detections', 'Front door people', 'My cars']);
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

test('zones are listed under their camera and once by name with a camera count', async () => {
  show(fakeFeedBox(), 'u1', CAMERAS);
  await screen.findByRole('list', { name: 'Detections' });
  await userEvent.click(screen.getByRole('button', { name: 'Filter' }));
  const zones = await screen.findByRole('region', { name: 'Zones' });
  const byName = await within(zones).findByRole('group', { name: 'By name' });
  // "Street" and "street" are one name, on two cameras.
  expect(within(byName).getByRole('checkbox', { name: 'Street, 2 cameras' })).toBeInTheDocument();
  expect(within(byName).getByRole('checkbox', { name: 'Drive, 1 camera' })).toBeInTheDocument();
  const gate = within(zones).getByRole('group', { name: 'Gate' });
  expect(
    within(gate)
      .getAllByRole('checkbox')
      .map((box) => box.getAttribute('aria-label') ?? box.closest('label')?.textContent),
  ).toEqual(['Street', 'Drive']);
  expect(within(zones).queryByRole('group', { name: 'Door' })).toBeNull();
});

test('leave out street on two cameras hides only those', async () => {
  const box = fakeFeedBox();
  show(box, 'u1', CAMERAS);
  await screen.findByRole('list', { name: 'Detections' });
  await userEvent.click(screen.getByRole('button', { name: 'Filter' }));
  const zones = await screen.findByRole('region', { name: 'Zones' });
  await userEvent.click(within(zones).getByRole('radio', { name: 'All except' }));
  await userEvent.click(await within(zones).findByRole('checkbox', { name: 'Street, 2 cameras' }));
  await userEvent.click(screen.getByRole('button', { name: 'Done' }));
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.getAll('notZone')).toEqual(['name:Street']);
  });
  const last = box.feedAsks().at(-1)?.query;
  // Every camera stays; only the zones of that name are left out.
  expect(last?.getAll('camera')).toEqual(['gate', 'yard', 'door']);
  expect(last?.getAll('zone')).toEqual([]);
  expect(screen.getByRole('button', { name: 'Filter, 1 set' })).toBeInTheDocument();
});

test('the sheet offers the box kinds once each by name with their pictograms and filters by kind', async () => {
  const box = fakeFeedBox();
  show(box);
  await screen.findByRole('list', { name: 'Detections' });
  await choose('All events');
  await screen.findByRole('list', { name: 'All events' });
  await userEvent.click(screen.getByRole('button', { name: 'Filter' }));
  const kinds = await screen.findByRole('region', { name: 'Event types' });
  const ticks = await within(kinds).findAllByRole('checkbox');
  // A camera's person and ours are one "Person"; a status report is never offered.
  expect(ticks.map((tick) => tick.closest('label')?.textContent)).toEqual([
    'Motion',
    'Person',
    'Tamper',
  ]);
  expect(kinds.querySelectorAll('[data-kind-icon]')).toHaveLength(3);
  await userEvent.click(within(kinds).getByRole('checkbox', { name: 'Tamper' }));
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.getAll('kind')).toEqual(['tamper']);
  });
});

test('the sheet time keeps the list to the last hour and counts as a condition', async () => {
  const box = fakeFeedBox();
  show(box);
  await screen.findByRole('list', { name: 'Detections' });
  expect(box.feedAsks().at(-1)?.query.get('from')).toBeNull();
  await userEvent.click(screen.getByRole('button', { name: 'Filter' }));
  const time = await screen.findByRole('region', { name: 'Time' });
  await userEvent.click(within(time).getByRole('combobox', { name: 'Time' }));
  await userEvent.click(await screen.findByRole('option', { name: 'Last hour' }));
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('from')).toBe(
      new Date(FAKE_NOW - 3_600_000).toISOString(),
    );
  });
  expect(box.feedAsks().at(-1)?.query.get('to')).toBe(new Date(FAKE_NOW).toISOString());
  await userEvent.click(screen.getByRole('button', { name: 'Done' }));
  expect(screen.getByRole('button', { name: 'Filter, 1 set' })).toBeInTheDocument();
  // Clear sets any time again.
  await userEvent.click(screen.getByRole('button', { name: 'Filter, 1 set' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Clear' }));
  await waitFor(() => {
    expect(box.feedAsks().at(-1)?.query.get('from')).toBeNull();
  });
});
