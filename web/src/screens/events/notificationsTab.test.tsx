import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { FilterSubscription, Me, SavedFilter } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { NoticeLogCard, NotificationsList, OthersSubscriptionsCard } from './NotificationsTab';
import {
  activityText,
  groupsByCamera,
  groupsByKind,
  lastFiredText,
  loggedFilterName,
  noticeRows,
  plainFilterName,
  valueText,
} from './notificationRows';

const VIEWER: Me = { ...ADMIN_ME, id: 'ann', name: 'Ann', isAdmin: false };

function setup(as?: 'view') {
  const box = createMockControlPlane(Date.now(), as ? { as } : {});
  const api = createApiClient({ fetch: box.fetch });
  return { api, me: as ? VIEWER : ADMIN_ME };
}

function show(ui: React.ReactNode, harness: ReturnType<typeof setup>) {
  return render(
    <ApiContext value={harness.api}>
      <AsAdmin me={harness.me}>{ui}</AsAdmin>
    </ApiContext>,
  );
}

const filter = (over: Partial<SavedFilter>): SavedFilter => ({
  id: 'f',
  name: 'F',
  visibility: 'private',
  builtIn: null,
  ownerUserId: 'you',
  createdBy: 'you',
  conditions: { version: 1, all: [] },
  revision: 1,
  created: '2026-11-01T00:00:00Z',
  updated: '2026-11-01T00:00:00Z',
  hiddenCameras: 0,
  ...over,
});

const subscription = (over: Partial<FilterSubscription>): FilterSubscription => ({
  id: 's',
  userId: 'you',
  filterId: 'f',
  channels: ['push'],
  level: 'normal',
  breakSeconds: null,
  quietHours: null,
  setBy: 'self',
  setByUserId: null,
  policy: 'may_leave',
  pausedUntil: null,
  mayLeave: true,
  followsLevel: true,
  nudge: 0,
  urgency: 'normal',
  ...over,
});

const NOW = Date.parse('2026-11-08T15:00:00');

test('the groups: the box first, then System, Mine, Shared; built-ins first in System', () => {
  const rows = noticeRows(
    [
      filter({ id: 'shared', name: 'Gate', visibility: 'public', ownerUserId: null }),
      filter({ id: 'mine', name: 'My cars' }),
      filter({ id: 'theirs', name: "Ed's", ownerUserId: 'ed' }),
      filter({
        id: 'motion',
        name: 'onvif_profile_t.motion',
        builtIn: 'system:onvif_profile_t.motion',
        ownerUserId: null,
      }),
      filter({ id: 'all', name: 'All events', builtIn: 'all_events', ownerUserId: null }),
      filter({
        id: 'storage',
        name: 'Storage problem',
        builtIn: 'system:storage_problem',
        ownerUserId: null,
      }),
      filter({
        id: 'offline',
        name: 'Camera offline',
        builtIn: 'system:camera_offline',
        ownerUserId: null,
      }),
    ],
    'you',
    new Map(),
    new Map(),
  );
  expect(
    groupsByKind(rows).map((group) => [group.label, group.rows.map((row) => row.filter.id)]),
  ).toEqual([
    ['Bullseye', ['offline', 'storage']],
    // A kind's own system filter is not in the design: left out while I am not subscribed to it.
    ['System', ['all']],
    ['Mine', ['mine']],
    ['Shared', ['shared']],
  ]);
  // Someone else's private filter can never notify me: not listed.
  expect(rows.some((row) => row.filter.id === 'theirs')).toBe(false);
  // Subscribed to a kind's own system filter: it is listed, named plainly, under System.
  const kept = noticeRows(
    [
      filter({
        id: 'person',
        name: 'server_analytics.person',
        builtIn: 'system:server_analytics.person',
        ownerUserId: null,
      }),
    ],
    'you',
    new Map([['person', subscription({ filterId: 'person' })]]),
    new Map(),
  );
  expect(
    groupsByKind(kept).map((group) => [group.label, group.rows.map((row) => row.name)]),
  ).toEqual([['System', ['Person (Bullseye detections)']]]);
  // The box's own group and order are the filter lists' (filterSections): a module's group too.
  const theirs = noticeRows(
    [filter({ id: 'plates', name: 'Plates', group: 'plates' }), filter({ id: 'mine' })],
    'you',
    new Map(),
    new Map(),
  );
  expect(
    groupsByKind(theirs, [
      { id: 'plates', label: 'Plates', order: 50 },
      { id: 'mine', label: 'Mine', order: 100 },
    ]).map((group) => group.label),
  ).toEqual(['Plates', 'Mine']);
});

test('plain names: the box notices by their words, a camera event by its kind and source, never a raw id', () => {
  expect(
    plainFilterName(
      filter({ builtIn: 'system:recorder_unreachable', name: 'Recorder unreachable' }),
    ),
  ).toBe('Recorder not answering');
  expect(
    plainFilterName(
      filter({ builtIn: 'system:onvif_profile_t.motion', name: 'onvif_profile_t.motion' }),
    ),
  ).toBe('Motion (camera alarms)');
  expect(
    plainFilterName(
      filter({ builtIn: 'system:server_analytics.person', name: 'server_analytics.person' }),
    ),
  ).toBe('Person (Bullseye detections)');
  expect(plainFilterName(filter({ name: 'Front door' }))).toBe('Front door');
});

test('the value text: the urgency, the channels only for an override, a pause, Off with none', () => {
  expect(valueText(null, NOW)).toBe('Off');
  expect(valueText(subscription({}), NOW)).toBe('Normal');
  expect(valueText(subscription({ followsLevel: false, channels: ['email'] }), NOW)).toBe(
    'Normal, e-mail only',
  );
  expect(
    valueText(
      subscription({ level: 'critical', followsLevel: false, channels: ['push', 'email'] }),
      NOW,
    ),
  ).toBe('Critical, push and e-mail');
  expect(
    valueText(subscription({ pausedUntil: new Date(NOW + 3_600_000).toISOString() }), NOW),
  ).toMatch(/^Normal, paused until /);
  expect(valueText(subscription({}), NOW)).not.toMatch(/·/);
});

test('last fired: a time today, days before, nothing when never', () => {
  expect(lastFiredText(new Date(NOW - 60_000).toISOString(), NOW)).toMatch(/^\d{1,2}:\d{2}/);
  expect(lastFiredText(new Date(NOW - 12 * 86_400_000).toISOString(), NOW)).toBe('12 d');
  expect(lastFiredText(undefined, NOW)).toBe('');
  expect(
    activityText({ filterId: 'f', today: 3, lastAt: new Date(NOW - 60_000).toISOString() }, NOW),
  ).toMatch(/^3 today, last at \d{1,2}:\d{2}/);
  expect(activityText(undefined, NOW)).toBe('Nothing sent yet');
});

test('the Cameras view: box-wide notices on top, then under each camera what can notify from it', () => {
  const rows = noticeRows(
    [
      filter({ id: 'storage', builtIn: 'system:storage_problem', ownerUserId: null }),
      filter({ id: 'offline', builtIn: 'system:camera_offline', ownerUserId: null }),
      filter({
        id: 'gate-only',
        name: 'Gate cars',
        conditions: { version: 1, all: [{ kind: 'camera', include: ['gate'], leaveOut: [] }] },
      }),
    ],
    'you',
    new Map(),
    new Map(),
  );
  const devices = [
    { id: 'gate', name: 'Gate' },
    { id: 'yard', name: 'Yard' },
  ] as unknown as Parameters<typeof groupsByCamera>[1];
  expect(
    groupsByCamera(rows, devices).map((group) => [
      group.label,
      group.rows.map((row) => row.filter.id),
    ]),
  ).toEqual([
    ['Bullseye', ['storage']],
    ['Gate', ['offline', 'gate-only']],
    ['Yard', ['offline']],
  ]);
});

test('the tab: the box first with its tiles, plain names, no icon on a filter row, no raw ids', async () => {
  const harness = setup();
  const gate = (await harness.api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  await harness.api.putMyFilterSubscription(gate.id, { channels: ['email'], level: 'normal' });
  const { container } = show(<NotificationsList devices={[]} />, harness);

  const box = await screen.findByRole('list', { name: 'Bullseye' });
  expect(within(box).getAllByRole('listitem')[0]).toHaveTextContent('Camera offline');
  expect(box.querySelectorAll('[data-icon-tile]').length).toBeGreaterThan(0);
  const shared = await screen.findByRole('list', { name: 'Shared' });
  const gateRow = within(shared)
    .getAllByRole('listitem')
    .find((item) => item.textContent.startsWith('Gate'));
  expect(gateRow).toHaveTextContent('Normal, e-mail only');
  for (const name of ['System', 'Shared']) {
    const list = screen.getByRole('list', { name });
    expect(list.querySelectorAll('[data-icon-tile], svg').length).toBe(0);
  }
  // System is All events and Detections: the detector's old row of one label stays out.
  expect(
    within(screen.getByRole('list', { name: 'System' }))
      .getAllByRole('switch')
      .map(
        (one) =>
          one.getAttribute('aria-labelledby') &&
          document.getElementById(one.getAttribute('aria-labelledby') ?? '')?.textContent,
      ),
  ).toEqual(['All events', 'Detections']);
  const words = container.textContent;
  expect(words).not.toMatch(/system:|[a-z]+_[a-z_]+\.[a-z]+/);
  expect(words).not.toMatch(/[·›]/);
  expect(words).not.toContain('Loading');
  // The box's group comes before every filter group.
  expect(words.indexOf('Bullseye')).toBeLessThan(words.indexOf('System'));
});

test('the switch subscribes and unsubscribes', async () => {
  const harness = setup();
  show(<NotificationsList devices={[]} />, harness);
  const user = userEvent.setup();
  const box = await screen.findByRole('list', { name: 'Bullseye' });
  const offline = within(box).getByRole('switch', { name: 'Camera offline' });
  expect(offline).toHaveAttribute('aria-checked', 'false');

  await user.click(offline);
  await waitFor(() => {
    expect(offline).toHaveAttribute('aria-checked', 'true');
  });
  let mine = await harness.api.listMySubscriptions();
  expect(mine.map((one) => [one.level, one.followsLevel])).toEqual([['normal', true]]);
  expect(within(box).getAllByRole('listitem')[0]).toHaveTextContent('Normal');

  await user.click(offline);
  await waitFor(() => {
    expect(offline).toHaveAttribute('aria-checked', 'false');
  });
  mine = await harness.api.listMySubscriptions();
  expect(mine).toEqual([]);
});

test('the break of a filter with a list says that a list keeps to its own', async () => {
  const harness = setup();
  const lists = await harness.api.createFilter({
    name: 'Cars',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'list_match', lists: ['list-staff'] }] },
  });
  const gate = (await harness.api.listFilters()).filters.find((one) => one.name === 'Gate');
  for (const id of [lists.id, gate?.id ?? ''])
    await harness.api.putMyFilterSubscription(id, { channels: null, level: 'normal' });
  show(<NotificationsList devices={[]} />, harness);
  const user = userEvent.setup();
  const shared = await screen.findByRole('list', { name: 'Shared' });
  const words = "Matches of a list follow that list's break, not this one.";

  await user.click(within(shared).getByRole('button', { name: /^Cars/ }));
  const cars = await screen.findByRole('complementary', { name: 'Cars' });
  await user.click(await within(cars).findByRole('button', { name: /^At most once every: / }));
  expect(await within(cars).findByText(words)).toBeInTheDocument();

  await user.click(within(shared).getByRole('button', { name: /^Gate/ }));
  const other = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(await within(other).findByRole('button', { name: /^At most once every: / }));
  expect(within(other).queryByText(words)).toBeNull();
});

test('a break under 5 minutes of a filter with a name says that each name keeps its own', async () => {
  const harness = setup();
  const made = await harness.api.createFilter({
    name: 'Van',
    visibility: 'private',
    conditions: { version: 1, all: [{ kind: 'identity_match', identities: ['vehicle-van'] }] },
  });
  const words = 'Each name tells you at most once every 5 minutes, also with a shorter time here.';
  for (const [breakSeconds, said] of [
    [60, true],
    [600, false],
  ] as const) {
    await harness.api.putMyFilterSubscription(made.id, {
      channels: null,
      level: 'normal',
      breakSeconds,
    });
    show(<NotificationsList devices={[]} openFilterId={made.id} />, harness);
    const user = userEvent.setup();
    const panel = await screen.findByRole('complementary', { name: 'Van' });
    await user.click(await within(panel).findByRole('button', { name: /^At most once every: / }));
    expect(within(panel).queryByText(words) !== null).toBe(said);
    cleanup();
  }
});

test('a row opens its panel: the name, the notices, the fields, two text buttons and a plain link; Send a test calls the route', async () => {
  const harness = setup();
  const gate = (await harness.api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  const made = await harness.api.putMyFilterSubscription(gate.id, {
    channels: null,
    level: 'important',
  });
  const sent = vi.spyOn(harness.api, 'testSubscription');
  show(<NotificationsList devices={[]} />, harness);
  const user = userEvent.setup();

  const shared = await screen.findByRole('list', { name: 'Shared' });
  await user.click(within(shared).getByRole('button', { name: /^Gate/ }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  expect(within(panel).getByText(/today|Nothing sent yet/)).toBeInTheDocument();
  // Calm label and value rows; no Save button: each change saves itself.
  expect(within(panel).getByRole('button', { name: 'Urgency: Important' })).toBeInTheDocument();
  expect(
    within(panel).getByRole('button', { name: /^Channels: As in Settings/ }),
  ).toBeInTheDocument();
  expect(
    within(panel).getByRole('button', { name: /^At most once every: / }),
  ).not.toHaveAccessibleName(/…/);
  expect(within(panel).queryByRole('button', { name: 'Save' })).toBeNull();
  const test = within(panel).getByRole('button', { name: 'Send a test' });
  const pause = within(panel).getByRole('button', { name: 'Pause 1 h' });
  for (const button of [test, pause]) expect(button.querySelector('svg')).toBeNull();

  // A press on Urgency edits it in place; a choice saves itself.
  await user.click(within(panel).getByRole('button', { name: 'Urgency: Important' }));
  await user.click(within(panel).getByRole('radio', { name: 'Critical' }));
  await waitFor(async () => {
    const [now] = await harness.api.listMySubscriptions();
    expect(now?.level).toBe('critical');
  });
  expect(await within(panel).findByRole('button', { name: 'Urgency: Critical' })).toBeVisible();

  // Channels: custom for this filter, saved as the switch flips.
  await user.click(within(panel).getByRole('button', { name: /^Channels: / }));
  await user.click(within(panel).getByRole('switch', { name: 'Custom for this filter' }));
  await waitFor(async () => {
    const [now] = await harness.api.listMySubscriptions();
    expect(now?.followsLevel).toBe(false);
  });
  expect(await within(panel).findByRole('button', { name: /^Channels: Custom: / })).toBeVisible();
  // The channels are one CheckboxTree; the last one kept cannot be unticked, and a critical one says why.
  const ticks = within(panel).getByRole('group', { name: 'Channels' });
  await user.click(within(ticks).getByRole('checkbox', { name: 'Push' }));
  await user.click(within(ticks).getByRole('checkbox', { name: 'E-mail' }));
  await waitFor(async () => {
    const [now] = await harness.api.listMySubscriptions();
    expect(now?.channels).toHaveLength(1);
  });
  const [kept] = (await harness.api.listMySubscriptions())[0]?.channels ?? [];
  const keptBox = within(ticks).getByRole('checkbox', {
    name: kept === 'email' ? 'E-mail' : 'Push',
  });
  await waitFor(() => {
    expect(keptBox).toBeDisabled();
  });
  expect(keptBox).toBeChecked();
  expect(keptBox).toHaveAttribute('title', 'Critical notices keep at least one channel.');
  const edit = within(panel).getByRole('link', { name: 'Edit the filter' });
  expect(edit).toHaveAttribute('href', `#/events?filter=${gate.id}`);
  expect(edit.querySelector('svg')).toBeNull();
  expect(panel.textContent).not.toMatch(/[›·]/);

  await user.click(test);
  expect(sent).toHaveBeenCalledWith(made.id);
  await waitFor(() => {
    expect(within(panel).getByRole('button', { name: /Sent/ })).toBeInTheDocument();
  });

  // Pause 1 h keeps the rest of the subscription and pauses it.
  await user.click(pause);
  await waitFor(async () => {
    const [kept] = await harness.api.listMySubscriptions();
    expect(kept?.level).toBe('critical');
    expect(kept?.pausedUntil).not.toBeNull();
  });
});

test("a link with a filter opens that row's panel with the tab", async () => {
  const harness = setup();
  const gate = (await harness.api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  show(<NotificationsList devices={[]} openFilterId={gate.id} />, harness);

  expect(await screen.findByRole('switch', { name: 'Notify me' })).toBeInTheDocument();
  expect(screen.getByRole('heading', { name: 'Gate' })).toBeInTheDocument();
});

test('a link to a filter no longer listed says so', async () => {
  show(<NotificationsList devices={[]} openFilterId="gone" />, setup());

  expect(await screen.findByText('That filter is no longer listed')).toBeInTheDocument();
  expect(screen.queryByRole('switch', { name: 'Notify me' })).toBeNull();
});

test('an admin sets subscriptions of others, per user', async () => {
  const harness = setup();
  show(<OthersSubscriptionsCard />, harness);
  const user = userEvent.setup();
  await screen.findByRole('combobox', { name: 'User' });
  await chooseOption('User', 'Ann', user);
  await chooseOption('Subscribe them to', 'Gate', user);
  await chooseOption('For me', 'One level louder', user);
  await user.click(screen.getByRole('button', { name: 'Subscribe them' }));
  const theirs = await screen.findByRole('list', { name: 'Their subscriptions' });
  await waitFor(() => {
    expect(theirs).toHaveTextContent('Important, set by admin');
  });
  const listed = await harness.api.listSubscriptions({ user: 'ann' });
  expect(listed.map((one) => [one.level, one.setBy])).toEqual([['important', 'admin']]);
});

test('the user and the filter to subscribe them to are settings rows, label left, select right', async () => {
  show(<OthersSubscriptionsCard />, setup());
  const who = await screen.findByRole('combobox', { name: 'User' });
  const what = screen.getByRole('combobox', { name: 'Subscribe them to' });
  expect(who.closest('[data-setting-row]')).toHaveAttribute('data-setting-row', 'label:User');
  expect(what.closest('[data-setting-row]')).toHaveAttribute(
    'data-setting-row',
    'label:Subscribe them to',
  );
});

test('subscriptions of others name a system filter plainly, never by its raw name', async () => {
  const harness = setup();
  show(<OthersSubscriptionsCard />, harness);
  const user = userEvent.setup();
  await screen.findByRole('combobox', { name: 'User' });
  await chooseOption('User', 'Ann', user);
  await chooseOption('Subscribe them to', 'Recorder not answering', user);
  await user.click(screen.getByRole('button', { name: 'Subscribe them' }));
  const theirs = await screen.findByRole('list', { name: 'Their subscriptions' });
  await waitFor(() => {
    expect(theirs).toHaveTextContent('Recorder not answering');
  });
  expect(theirs).not.toHaveTextContent('Recorder unreachable');
});

test('a viewer has no subscriptions of others', async () => {
  show(<OthersSubscriptionsCard />, setup('view'));
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(screen.queryByRole('combobox', { name: 'User' })).toBeNull();
});

test('notices sent show the filter, its revision, the channel, the level and the result', async () => {
  const harness = setup();
  const filters = await harness.api.listFilters();
  const all = filters.filters.find((one) => one.builtIn === 'all_events');
  if (!all) throw new Error('no All events');
  await harness.api.putMyFilterSubscription(all.id, { channels: ['push'], level: 'critical' });
  show(<NoticeLogCard />, harness);
  const table = await screen.findByRole('table');
  expect(
    within(table)
      .getAllByRole('columnheader')
      .map((cell) => cell.textContent),
  ).toEqual(['Sent', 'To', 'Filter', 'Revision', 'Channel', 'Level', 'Result']);
  const [first] = within(table).getAllByRole('row').slice(1);
  expect(first).toHaveTextContent(/AdminAll events1PushCriticalSent/);
});

test('notifications sent name a system filter plainly, and one gone as no longer listed', () => {
  expect(
    loggedFilterName(
      filter({ builtIn: 'system:recorder_unreachable', name: 'Recorder unreachable' }),
    ),
  ).toBe('Recorder not answering');
  expect(loggedFilterName(filter({ name: 'Front door' }))).toBe('Front door');
  expect(loggedFilterName(undefined)).toBe('A filter no longer listed');
});

test('a tab with nothing in it says what a filter would do and begins one, Notify me on', async () => {
  const harness = setup();
  vi.spyOn(harness.api, 'listFilters').mockResolvedValue({ filters: [], groups: [] });
  const user = userEvent.setup();
  show(<NotificationsList devices={[]} />, harness);
  expect(await screen.findByText('Nothing can notify you yet')).toBeVisible();
  expect(
    screen.getByText(
      'A filter picks the events you are told about, such as a person at one camera.',
    ),
  ).toBeVisible();

  await user.click(screen.getByRole('button', { name: 'New filter' }));
  expect(window.location.hash).toBe('#/events?newFilter=notify');
  window.location.hash = '';
});

test('filters that could not be read are not taken for none: no New filter in their place', async () => {
  const harness = setup();
  vi.spyOn(harness.api, 'listFilters').mockRejectedValue(new Error('away'));
  show(<NotificationsList devices={[]} />, harness);
  expect(await screen.findByRole('heading', { name: 'Notifications' })).toBeVisible();
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'New filter' })).toBeNull();
  });
});

/** The panel of a filter that notifies me, and its writes: each waits until it is told to answer. */
async function slowPanel() {
  const harness = setup();
  const gate = (await harness.api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  await harness.api.putMyFilterSubscription(gate.id, { channels: null, level: 'normal' });
  const waiting: (() => void)[] = [];
  const api: typeof harness.api = {
    ...harness.api,
    putMyFilterSubscription: (id, draft) =>
      new Promise((resolve, reject) => {
        waiting.push(() => {
          harness.api.putMyFilterSubscription(id, draft).then(resolve, reject);
        });
      }),
  };
  show(<NotificationsList devices={[]} openFilterId={gate.id} />, { ...harness, api });
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  return {
    panel,
    user: userEvent.setup(),
    stored: async () => (await harness.api.listMySubscriptions())[0],
    answer: async () => {
      await waitFor(() => {
        expect(waiting).not.toHaveLength(0);
      });
      waiting.shift()?.();
    },
  };
}

test('a second choice made while the first is being saved does not undo it', async () => {
  const { panel, user, stored, answer } = await slowPanel();
  await user.click(within(panel).getByRole('button', { name: 'Urgency: Normal' }));
  await user.click(within(panel).getByRole('radio', { name: 'Critical' }));
  await user.click(within(panel).getByRole('button', { name: 'Pause 1 h' }));
  await answer();
  await answer();
  await waitFor(async () => {
    const now = await stored();
    expect(now?.pausedUntil).not.toBeNull();
    expect(now?.level).toBe('critical');
  });
});

test('a time typed just before the panel is closed is saved all the same', async () => {
  const { panel, user, stored, answer } = await slowPanel();
  await user.click(within(panel).getByRole('button', { name: /^At most once every: / }));
  const time = within(panel).getByRole('spinbutton', { name: 'At most once every' });
  await user.clear(time);
  await user.type(time, '7');
  const typed = (await stored())?.breakSeconds;
  await user.click(within(panel).getByRole('button', { name: 'Close' }));
  await answer();
  await waitFor(async () => {
    expect((await stored())?.breakSeconds).not.toBe(typed);
  });
});

/** Gate and Van, both notifying me, Van with a break of its own; Gate's panel open, each write held. */
async function twoFilters() {
  const harness = setup();
  const gate = (await harness.api.listFilters()).filters.find((one) => one.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  const van = await harness.api.createFilter({
    name: 'Van',
    visibility: 'public',
    conditions: { version: 1, all: [{ kind: 'label', include: ['vehicle'], leaveOut: [] }] },
  });
  await harness.api.putMyFilterSubscription(gate.id, { channels: null, level: 'normal' });
  await harness.api.putMyFilterSubscription(van.id, {
    channels: null,
    level: 'normal',
    breakSeconds: 90,
  });
  const held: { id: string; settle: (how: 'answer' | 'refuse') => void }[] = [];
  const api: typeof harness.api = {
    ...harness.api,
    putMyFilterSubscription: (id, draft) =>
      new Promise((resolve, reject) => {
        held.push({
          id,
          settle: (how) => {
            if (how === 'refuse') reject(new Error('away'));
            else harness.api.putMyFilterSubscription(id, draft).then(resolve, reject);
          },
        });
      }),
  };
  show(<NotificationsList devices={[]} openFilterId={gate.id} />, { ...harness, api });
  await screen.findByRole('complementary', { name: 'Gate' });
  const user = userEvent.setup();
  const panelOf = (name: string) => within(screen.getByRole('complementary', { name }));
  return {
    user,
    held,
    gate: gate.id,
    van: van.id,
    panelOf,
    openRow: async (name: string) => {
      await user.click(await screen.findByRole('button', { name: new RegExp(`^${name}`) }));
      return panelOf(name);
    },
    typeBreak: async (name: string, minutes: string) => {
      await user.click(panelOf(name).getByRole('button', { name: /^At most once every: / }));
      const time = panelOf(name).getByRole('spinbutton', { name: 'At most once every' });
      await user.clear(time);
      await user.type(time, minutes);
    },
    settle: async (id: string, how: 'answer' | 'refuse' = 'answer') => {
      await waitFor(() => {
        expect(held.some((one) => one.id === id)).toBe(true);
      });
      const at = held.findIndex((one) => one.id === id);
      held.splice(at, 1)[0]?.settle(how);
    },
    stored: async (id: string) =>
      (await harness.api.listMySubscriptions()).find((one) => one.filterId === id),
  };
}

test('a choice for one filter made while another is being saved is built on its own, and each keeps its own', async () => {
  const at = await twoFilters();
  await at.user.click(at.panelOf('Gate').getByRole('button', { name: 'Urgency: Normal' }));
  await at.user.click(at.panelOf('Gate').getByRole('radio', { name: 'Critical' }));
  const van = await at.openRow('Van');
  await at.user.click(van.getByRole('button', { name: 'Pause 1 h' }));
  // Neither waits for the other.
  await waitFor(() => {
    expect(at.held.map((one) => one.id).sort()).toEqual([at.gate, at.van].sort());
  });
  await at.settle(at.gate);
  await at.settle(at.van);
  await waitFor(async () => {
    expect(await at.stored(at.van)).toMatchObject({
      level: 'normal',
      breakSeconds: 90,
      pausedUntil: expect.any(String) as string,
    });
  });
  expect(await at.stored(at.gate)).toMatchObject({ level: 'critical', pausedUntil: null });
});

test('a pause pressed while a break is being typed is not undone by the break', async () => {
  const at = await twoFilters();
  await at.typeBreak('Gate', '7');
  await at.user.click(at.panelOf('Gate').getByRole('button', { name: 'Pause 1 h' }));
  await at.settle(at.gate);
  await at.settle(at.gate);
  await waitFor(async () => {
    expect(await at.stored(at.gate)).toMatchObject({
      breakSeconds: 420,
      pausedUntil: expect.any(String) as string,
    });
  });
});

test('a break typed just before another filter is opened is sent, to the filter it was typed for', async () => {
  const at = await twoFilters();
  await at.typeBreak('Gate', '7');
  const van = await at.openRow('Van');
  await at.settle(at.gate);
  await waitFor(async () => {
    expect((await at.stored(at.gate))?.breakSeconds).toBe(420);
  });
  expect((await at.stored(at.van))?.breakSeconds).toBe(90);
  // Van shows its own.
  expect(van.queryByRole('spinbutton', { name: 'At most once every' })).toBeNull();
  expect(van.getByRole('button', { name: /^At most once every: / })).toHaveAccessibleName(/90 sec/);
});

test('a panel closed and opened again during a save builds on what that save stores', async () => {
  const at = await twoFilters();
  await at.user.click(at.panelOf('Gate').getByRole('button', { name: 'Urgency: Normal' }));
  await at.user.click(at.panelOf('Gate').getByRole('radio', { name: 'Critical' }));
  await at.user.click(at.panelOf('Gate').getByRole('button', { name: 'Close' }));
  const gate = await at.openRow('Gate');
  await at.user.click(gate.getByRole('button', { name: 'Pause 1 h' }));
  await at.settle(at.gate);
  await at.settle(at.gate);
  await waitFor(async () => {
    expect(await at.stored(at.gate)).toMatchObject({
      level: 'critical',
      pausedUntil: expect.any(String) as string,
    });
  });
});

test('a refused choice is not part of the next save', async () => {
  const at = await twoFilters();
  await at.user.click(at.panelOf('Gate').getByRole('button', { name: 'Urgency: Normal' }));
  await at.user.click(at.panelOf('Gate').getByRole('radio', { name: 'Critical' }));
  await at.user.click(at.panelOf('Gate').getByRole('button', { name: 'Pause 1 h' }));
  await at.settle(at.gate, 'refuse');
  await at.settle(at.gate);
  await waitFor(async () => {
    expect(await at.stored(at.gate)).toMatchObject({
      level: 'normal',
      pausedUntil: expect.any(String) as string,
    });
  });
});

test('a break typed before the filter is switched off does not switch it on again', async () => {
  const at = await twoFilters();
  await at.typeBreak('Gate', '7');
  await at.user.click(at.panelOf('Gate').getByRole('switch', { name: 'Notify me' }));
  await waitFor(async () => {
    expect(await at.stored(at.gate)).toBeUndefined();
  });
  // Longer than a typed break rests before it goes.
  await new Promise((resolve) => setTimeout(resolve, 800));
  expect(at.held).toEqual([]);
});
