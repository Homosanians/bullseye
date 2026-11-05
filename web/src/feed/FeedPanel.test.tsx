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

test('the feed opens on alerts and remembers the choice per user', async () => {
  const box = fakeFeedBox();
  const first = show(box);
  await screen.findByRole('list', { name: 'Alerts' });
  expect(box.feedAsks()[0]?.query.get('show')).toBe('alerts');
  await choose('Detections');
  await screen.findByRole('list', { name: 'Detections' });
  first.unmount();

  // The same user again: Detections. Another user on this browser: Alerts, their default.
  show(box, 'u1').unmount();
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
  show(box, 'u2');
  await screen.findByRole('list', { name: 'Alerts' });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('alerts');
});

test('alerts list urgent first, each with its rule and urgent in words', async () => {
  show(fakeFeedBox());
  const list = await screen.findByRole('list', { name: 'Alerts' });
  const rows = within(list).getAllByTestId('feed-row');
  expect(rows[0]).toHaveTextContent(/Urgent · Front door people/);
  expect(within(list).getByRole('heading', { name: 'Urgent' })).toBeInTheDocument();
  expect(rows[1]).toHaveTextContent('Gate vehicles');
});

test('detections never shows motion or system events', async () => {
  const box = fakeFeedBox();
  show(box);
  await choose('Detections');
  const list = await screen.findByRole('list', { name: 'Detections' });
  expect(box.feedAsks().at(-1)?.query.get('show')).toBe('detections');
  expect(within(list).getAllByTestId('feed-row')).toHaveLength(2);
  expect(within(list).queryByText('Motion')).toBeNull();
  await choose('All events');
  const all = await screen.findByRole('list', { name: 'All events' });
  expect(within(all).getAllByTestId('feed-row')).toHaveLength(3);
});

test("the picker lists the user's views after all events", async () => {
  show(fakeFeedBox({ views: [{ id: 'v1', name: 'No street', filter: {}, position: 0 }] }));
  await screen.findByRole('list', { name: 'Alerts' });
  await userEvent.click(picker());
  const names = (await screen.findAllByRole('option')).map((option) => option.textContent);
  expect(names).toEqual(['Alerts', 'Detections', 'All events', 'No street']);
});

test('save as view adds a tab and its menu renames and deletes it', async () => {
  const box = fakeFeedBox();
  show(box);
  await choose('Detections');
  await userEvent.click(await screen.findByRole('button', { name: 'View' }));
  await userEvent.click(screen.getByRole('menuitem', { name: 'Save as view' }));
  await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'Mine');
  await userEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(picker()).toHaveTextContent('Mine');
  });
  expect(box.views().map((view) => view.name)).toEqual(['Mine']);

  await userEvent.click(screen.getByRole('button', { name: 'View' }));
  await userEvent.click(screen.getByRole('menuitem', { name: 'Rename view' }));
  const name = screen.getByRole('textbox', { name: 'Name' });
  await userEvent.clear(name);
  await userEvent.type(name, 'Ours');
  await userEvent.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(picker()).toHaveTextContent('Ours');
  });

  await userEvent.click(screen.getByRole('button', { name: 'View' }));
  await userEvent.click(screen.getByRole('menuitem', { name: 'Delete view' }));
  await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(picker()).toHaveTextContent('Detections');
  });
  expect(box.views()).toEqual([]);
});

test('zones are listed under their camera and once by name with a camera count', async () => {
  show(fakeFeedBox(), 'u1', CAMERAS);
  await screen.findByRole('list', { name: 'Alerts' });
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
  await screen.findByRole('list', { name: 'Alerts' });
  await userEvent.click(screen.getByRole('button', { name: 'Filter' }));
  const zones = await screen.findByRole('region', { name: 'Zones' });
  await userEvent.click(within(zones).getByRole('radio', { name: 'Leave out' }));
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

test('why is this here names the rule', async () => {
  show(fakeFeedBox());
  const list = await screen.findByRole('list', { name: 'Alerts' });
  const [urgent] = within(list).getAllByTestId('feed-row');
  await userEvent.click(within(urgent as HTMLElement).getByRole('button', { name: 'More' }));
  await userEvent.click(screen.getByRole('menuitem', { name: 'Why is this here?' }));
  const dialog = await screen.findByRole('dialog', { name: 'Why is this here?' });
  expect(await within(dialog).findByText('Front door people')).toBeInTheDocument();
  expect(within(dialog).getByText('People entering Door')).toBeInTheDocument();
  expect(within(dialog).getByText('Not sent: you muted the rule')).toBeInTheDocument();
});

test('mute asks nothing and says muted until', async () => {
  const box = fakeFeedBox();
  show(box);
  const list = await screen.findByRole('list', { name: 'Alerts' });
  const [urgent] = within(list).getAllByTestId('feed-row');
  await userEvent.click(within(urgent as HTMLElement).getByRole('button', { name: 'More' }));
  await userEvent.click(screen.getByRole('menuitem', { name: 'Mute this rule for 1 h' }));
  expect(await screen.findByText('Muted until 13:00')).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).toBeNull();
  const mute = box.asked.find((one) => one.path === 'alert-rules/rule-door/mute');
  expect(mute?.method).toBe('PUT');
  expect(mute?.body).toEqual({ minutes: 60 });
});

test('the sheet offers the box kinds once each by name with their pictograms and filters by kind', async () => {
  const box = fakeFeedBox();
  show(box);
  await screen.findByRole('list', { name: 'Alerts' });
  await userEvent.click(screen.getByRole('button', { name: 'Filter' }));
  const kinds = await screen.findByRole('region', { name: 'Kinds' });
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
  await screen.findByRole('list', { name: 'Alerts' });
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
