import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { UserRound } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { AREAS, type Area } from '../screens/areas';
import { Events } from '../screens/events/Events';
import { NotificationsList } from '../screens/events/NotificationsTab';
import { CameraNotificationRows } from '../screens/settings/CameraNotifications';
import { PushDevicesCard } from '../screens/settings/NotificationsSection';
import { AsAdmin } from '../test/asAdmin';
import { stubViewportWidth } from '../test/viewport';
import { FilterEditor, newFilterDraft } from './FilterEditor';
import { ListCard } from './ListCard';

/*
 * Notify me is on, its notices go by push, and no device of mine is set up: nothing would come. Every
 * place that says Notify me says so in one line, with the way to set a device up. The mock starts as a
 * new server does: no device, no mail server, each level by push and e-mail.
 */

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

const WORDS = 'None of your devices gets notifications.';
const LINK = 'Set up a device';
const DEVICES = 'notifications/push/subscriptions';

/** A server whose calls are counted; `answers` stand in for it, by method and path. */
function server(answers: Record<string, () => Response | Promise<Response>> = {}) {
  const box = createMockControlPlane(Date.now());
  const asked: string[] = [];
  const fetch: Fetch = (input, init) => {
    const route = `${init?.method ?? 'GET'} ${input.replace(/^.*api\/v1\//, '').replace(/\?.*$/, '')}`;
    asked.push(route);
    const answer = answers[route];
    return answer === undefined ? box.fetch(input, init) : Promise.resolve(answer());
  };
  return { api: createApiClient({ fetch }), asked, fetch };
}

const made = (api: ApiClient, name = 'Gate cars') =>
  api.createFilter({ name, visibility: 'private', conditions: { version: 1, all: [] } });

/** A mail server, so that e-mail reaches me: I have an address. */
const setUpMail = (api: ApiClient) =>
  api.putMailServer({
    host: 'mail.example',
    port: 587,
    security: 'starttls',
    userName: '',
    fromAddress: 'bullseye@example.com',
  });
const BY_EMAIL = 'E-mail reaches you. None of your devices gets notifications.';

/** The line in any of its wordings, with its link: one that says more is a line all the same. */
const anyLine = () =>
  screen.queryByText(/None of your devices gets notifications/) ??
  screen.queryByRole('link', { name: LINK });

const addDevice = (api: ApiClient) =>
  api.addPushDevice({
    endpoint: 'https://push.example/other',
    keys: { p256dh: 'a', auth: 'b' },
    label: 'Chrome on Android',
  });

const show = (api: ApiClient, ui: ReactNode) => {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin>{ui}</AsAdmin>
    </ApiContext>,
  );
  return user;
};

const card = (filterId: string, name = 'Staff') => (
  <ListCard
    name={name}
    filterId={filterId}
    size="1 person"
    members={[{ id: 'a', name: 'Person A' }]}
    membersLabel={`On ${name}`}
    empty="No one on this list yet"
    emptyIcon={UserRound}
  />
);

const notifyRead = async () => {
  await waitFor(() => {
    expect(screen.getByRole('switch', { name: 'Notify me' })).toBeEnabled();
  });
  return screen.getByRole('switch', { name: 'Notify me' });
};

test("a list's card says that no device of mine gets notices once it notifies me, and leads to the place", async () => {
  const { api } = server();
  const { id } = await made(api);
  const user = show(api, card(id));
  const notify = await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(anyLine()).toBeNull();

  await user.click(notify);

  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  expect(screen.getByRole('link', { name: LINK })).toHaveAttribute('href', '#/preferences/device');

  await user.click(notify);
  await waitFor(() => {
    expect(anyLine()).toBeNull();
  });
});

test('another device of mine is enough: nothing is said of this one', async () => {
  const { api, asked } = server();
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(api, card(id));
  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  cleanup();

  await addDevice(api);
  show({ ...api }, card(id));
  await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(asked).toContain(`GET ${DEVICES}`);
  expect(anyLine()).toBeNull();
});

test.each([
  ['and it reaches me', true],
  ['and there is no mail server', false],
])('a list that tells me by e-mail alone needs no device, %s', async (_, mail) => {
  const { api } = server();
  if (mail) await setUpMail(api);
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: ['email'], nudge: 0 });
  show(api, card(id));
  await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(anyLine()).toBeNull();
});

test('devices that could not be read are not said to be none', async () => {
  const answers: Record<string, () => Response> = {};
  const { api } = server(answers);
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(api, card(id));
  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  cleanup();

  answers[`GET ${DEVICES}`] = () => new Response('', { status: 500 });
  show({ ...api }, card(id));
  await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(anyLine()).toBeNull();
});

test("until the devices are read a card says nothing, and keeps its members' place", async () => {
  let answer: (response: Response) => void = () => undefined;
  const { api } = server({
    [`GET ${DEVICES}`]: () =>
      new Promise<Response>((resolve) => {
        answer = resolve;
      }),
  });
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(api, card(id));
  await notifyRead();
  expect(anyLine()).toBeNull();
  // Drawn once, under the line: they never move down for it.
  expect(screen.queryByText('Person A')).toBeNull();

  answer(Response.json({ items: [] }));

  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(screen.getByText(WORDS)).toBeInTheDocument();
});

test('a page of cards reads my devices and my channels once', async () => {
  const { api, asked } = server();
  const one = await made(api, 'One');
  const two = await made(api, 'Two');
  for (const { id } of [one, two])
    await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(
    api,
    <>
      {card(one.id, 'One')}
      {card(two.id, 'Two')}
    </>,
  );
  await waitFor(() => {
    expect(screen.getAllByText(WORDS)).toHaveLength(2);
  });
  expect(asked.filter((route) => route === `GET ${DEVICES}`)).toHaveLength(1);
  expect(asked.filter((route) => route === 'GET notifications/delivery')).toHaveLength(1);
});

const editor = (filter = newFilterDraft({ id: 'you' }), notifyMe = true) => (
  <FilterEditor
    filter={filter}
    notifyMe={notifyMe}
    cameras={[{ id: 'gate', name: 'Gate' }]}
    search={{ cameras: [], sources: [], types: [] }}
    onSavedAs={vi.fn()}
    onChanged={vi.fn()}
    onDeleted={vi.fn()}
  />
);
const sentence = () => screen.getByTestId('filter-sentence');

test('the editor says it as Notify me is turned on, before Save, and asks before it leaves a draft', async () => {
  const { api } = server();
  const user = show(api, editor(undefined, false));
  const notify = await screen.findByRole('region', { name: 'Notify me' });
  expect(within(notify).queryByText(WORDS)).toBeNull();

  await user.click(within(notify).getByRole('switch', { name: 'Notify me' }));
  expect(within(notify).getByText(WORDS)).toBeInTheDocument();

  await user.click(within(notify).getByRole('link', { name: LINK }));
  const asks = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  expect(window.location.hash).toBe('');
  await user.click(within(asks).getByRole('button', { name: 'Discard changes' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/preferences/device');
  });
});

test('from a draft, Save and continue keeps the filter and goes on; refused, it stays with the refusal shown', async () => {
  let refuse = true;
  const { api, asked } = server();
  const create = api.createFilter.bind(api);
  const user = show(
    {
      ...api,
      createFilter: (draft) => (refuse ? Promise.reject(new Error('away')) : create(draft)),
    },
    editor(),
  );
  const leave = async () => {
    await user.click(await screen.findByRole('link', { name: LINK }));
    return screen.findByRole('dialog', { name: 'Leave the filter?' });
  };
  const ask = await leave();
  expect(
    within(ask)
      .getAllByRole('button')
      .map((one) => one.textContent),
  ).toEqual(expect.arrayContaining(['Keep editing', 'Discard changes', 'Save and continue']));
  await user.click(within(ask).getByRole('button', { name: 'Save and continue' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(window.location.hash).toBe('');
  expect(screen.getByRole('button', { name: 'Save' })).toHaveAccessibleDescription(/./);

  refuse = false;
  await user.click(within(await leave()).getByRole('button', { name: 'Save and continue' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/preferences/device');
  });
  const made = (await api.listFilters()).filters.find((one) => one.name === 'New filter');
  expect(made).toBeDefined();
  expect(asked).toContain(`PUT filters/${made?.id ?? ''}/subscription`);
});

test('kept editing while it saves, the filter is saved and the page stays', async () => {
  let answer: () => void = () => undefined;
  const { api } = server();
  const create = api.createFilter.bind(api);
  const user = show(
    {
      ...api,
      createFilter: (draft) =>
        new Promise((resolve, reject) => {
          answer = () => {
            create(draft).then(resolve, reject);
          };
        }),
    },
    editor(),
  );
  await user.click(await screen.findByRole('link', { name: LINK }));
  const ask = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  await user.click(within(ask).getByRole('button', { name: 'Save and continue' }));
  await user.click(within(ask).getByRole('button', { name: 'Keep editing' }));
  answer();
  await waitFor(async () => {
    expect((await api.listFilters()).filters.some((one) => one.name === 'New filter')).toBe(true);
  });
  expect(window.location.hash).toBe('');
});

/** A new filter whose Save waits until it is told to answer. */
function slowly(api: ApiClient) {
  const create = api.createFilter.bind(api);
  const waiting: (() => void)[] = [];
  return {
    api: {
      ...api,
      createFilter: (draft: Parameters<ApiClient['createFilter']>[0]) =>
        new Promise<Awaited<ReturnType<ApiClient['createFilter']>>>((resolve, reject) => {
          waiting.push(() => {
            create(draft).then(resolve, reject);
          });
        }),
    },
    answer: () => {
      waiting.forEach((one) => {
        one();
      });
    },
  };
}
const isSaved = (api: ApiClient) =>
  waitFor(async () => {
    expect((await api.listFilters()).filters.some((one) => one.name === 'New filter')).toBe(true);
  });
const saveAndContinue = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(await screen.findByRole('link', { name: LINK }));
  const ask = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  await user.click(within(ask).getByRole('button', { name: 'Save and continue' }));
};

test('an editor that is gone before its Save and continue ends leads nowhere', async () => {
  const { api } = server();
  const slow = slowly(api);
  const user = show(slow.api, editor());
  await saveAndContinue(user);
  cleanup();
  slow.answer();
  await isSaved(api);
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(window.location.hash).toBe('');
});

test('Back during a slow Save and continue: the filter is saved, and the page is the one Back leads to', async () => {
  stubViewportWidth(375);
  window.location.hash = '#/events?newFilter=notify';
  const { api } = server();
  const slow = slowly(api);
  const user = show(
    slow.api,
    <Events area={AREAS.find(({ id }) => id === 'events') as Area} path="?newFilter=notify" />,
  );
  await saveAndContinue(user);
  window.location.hash = '#/live';
  await new Promise((resolve) => setTimeout(resolve, 50));
  slow.answer();
  await isSaved(api);
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(window.location.hash).toBe('#/live');
});

test('conditions that cannot be saved are not offered to be', async () => {
  const { api } = server();
  const all = (await api.listFilters()).filters.find((one) => one.builtIn === 'all_events');
  if (all === undefined) throw new Error('no All events');
  await api.putMyFilterSubscription(all.id, { channels: null, nudge: 0 });
  const user = show(api, editor(all, false));
  const link = await screen.findByRole('link', { name: LINK });
  await user.click(screen.getByRole('button', { name: 'Person' }));
  await user.click(link);
  const ask = await screen.findByRole('dialog', { name: 'Leave the filter?' });
  expect(within(ask).getByRole('button', { name: 'Discard changes' })).toBeVisible();
  expect(within(ask).queryByRole('button', { name: 'Save and continue' })).toBeNull();
});

test('a press for a new tab or window asks nothing: the draft stays here', async () => {
  const { api } = server();
  show(api, editor());
  const link = await screen.findByRole('link', { name: LINK });
  // jsdom opens no tab: only whether the press was left to the browser is seen.
  const presses = [{ ctrlKey: true }, { metaKey: true }, { shiftKey: true }, { button: 1 }].map(
    (how) => fireEvent.click(link, how),
  );
  expect(presses).toEqual([true, true, true, true]);
  expect(screen.queryByRole('dialog')).toBeNull();
});

test('the line is announced as the switch brings it', async () => {
  const { api } = server();
  const { id } = await made(api);
  const user = show(api, card(id));
  const notify = await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  const regions = screen.getAllByRole('status');
  await user.click(notify);
  const line = await screen.findByText(WORDS);
  // A region that was there, empty: one that comes filled is often not read out.
  expect(regions).toContain(line.closest('[role="status"]'));
});

test('a phone set up elsewhere takes the line away as the page comes back into view, and its room stays', async () => {
  const { api } = server();
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(api, card(id));
  expect(await screen.findByRole('link', { name: LINK })).toBeInTheDocument();
  await addDevice(api);
  document.dispatchEvent(new Event('visibilitychange'));
  await waitFor(() => {
    expect(screen.queryByRole('link', { name: LINK })).toBeNull();
  });
  // What is under it does not jump: the line is hidden where it stood.
  expect(screen.getByText(WORDS).closest('[aria-hidden="true"]')).not.toBeNull();
});

test('while the line shows, my devices are read again every 30 s, and no more once it is gone', async () => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  try {
    const { api, asked } = server();
    const { id } = await made(api);
    await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
    show(api, card(id));
    expect(await screen.findByRole('link', { name: LINK })).toBeInTheDocument();
    const reads = () => asked.filter((route) => route === `GET ${DEVICES}`).length;
    expect(reads()).toBe(1);
    await addDevice(api);
    await vi.advanceTimersByTimeAsync(30_000);
    await waitFor(() => {
      expect(screen.queryByRole('link', { name: LINK })).toBeNull();
    });
    expect(reads()).toBe(2);
    await vi.advanceTimersByTimeAsync(90_000);
    expect(reads()).toBe(2);
  } finally {
    vi.useRealTimers();
  }
});

test('a refused refresh hides the line: none a while ago is not known to be none now', async () => {
  let refuse = false;
  const { api } = server();
  const list = api.listPushDevices.bind(api);
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(
    { ...api, listPushDevices: () => (refuse ? Promise.reject(new Error('away')) : list()) },
    card(id),
  );
  expect(await screen.findByRole('link', { name: LINK })).toBeInTheDocument();
  refuse = true;
  document.dispatchEvent(new Event('visibilitychange'));
  await waitFor(() => {
    expect(screen.queryByRole('link', { name: LINK })).toBeNull();
  });
});

test.each([
  ['a card', (id: string) => card(id)],
  ['the Notifications tab', () => <NotificationsList devices={[]} />],
])('on %s a refused refresh is asked again: the line comes back in its room', async (_, ui) => {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  try {
    let refuse = false;
    const { api } = server();
    const list = api.listPushDevices.bind(api);
    const { id } = await made(api);
    await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
    show(
      { ...api, listPushDevices: () => (refuse ? Promise.reject(new Error('away')) : list()) },
      ui(id),
    );
    expect(await screen.findByRole('link', { name: LINK })).toBeInTheDocument();
    // A laptop that wakes before its network does.
    refuse = true;
    await vi.advanceTimersByTimeAsync(30_000);
    await waitFor(() => {
      expect(screen.queryByRole('link', { name: LINK })).toBeNull();
    });
    await vi.advanceTimersByTimeAsync(30_000);
    expect(screen.queryByRole('link', { name: LINK })).toBeNull();
    refuse = false;
    await vi.advanceTimersByTimeAsync(30_000);
    expect(await screen.findByRole('link', { name: LINK })).toBeInTheDocument();
  } finally {
    vi.useRealTimers();
  }
});

test('an older server, which does not say what cannot reach me, leaves the page standing', async () => {
  const { api } = server();
  const older = { ...(await api.getDelivery()) };
  delete older.unreachable;
  show(
    createApiClient({
      fetch: server({ 'GET notifications/delivery': () => Response.json(older) }).fetch,
    }),
    editor(),
  );
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('Every event, on any camera. Notifies me.');
  });
});

test('devices that can no longer be read leave the sentence without a word of notices: nobody knows', async () => {
  let refuse = false;
  const { api } = server();
  const list = api.listPushDevices.bind(api);
  show(
    { ...api, listPushDevices: () => (refuse ? Promise.reject(new Error('away')) : list()) },
    editor(),
  );
  await waitFor(() => {
    expect(sentence()).toHaveTextContent(
      'Every event, on any camera. Does not notify me: no device is set up.',
    );
  });
  refuse = true;
  document.dispatchEvent(new Event('visibilitychange'));
  await waitFor(() => {
    expect(sentence()).toHaveTextContent(/^Every event, on any camera\.$/);
  });
});

test('the sentence does not say that a filter by push alone notifies me while I have no device', async () => {
  const { api } = server();
  await api.putDelivery({
    channels: { normal: ['push'], important: ['push'], critical: ['push'] },
  });
  show(api, editor());
  await waitFor(() => {
    expect(sentence()).toHaveTextContent(
      'Every event, on any camera. Does not notify me: no device is set up.',
    );
  });
  cleanup();

  await addDevice(api);
  show(api, editor());
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('Every event, on any camera. Notifies me.');
  });
  expect(anyLine()).toBeNull();
});

test('on a new server, with no device and no mail server, the sentence says that nothing comes, as the line does', async () => {
  const { api } = server();
  show(api, editor());
  const notify = await screen.findByRole('region', { name: 'Notify me' });
  expect(within(notify).getByText(WORDS)).toBeInTheDocument();
  expect(sentence()).toHaveTextContent('Does not notify me: no device is set up.');
});

test('a mail server without an address of mine brings nothing either', async () => {
  const { api } = server();
  await setUpMail(api);
  await api.putMyEmail(null);
  show(api, editor());
  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  expect(sentence()).toHaveTextContent('Does not notify me: no device is set up.');
});

test('where e-mail really reaches me the filter notifies me, and the line says so without a warning', async () => {
  const { api } = server();
  await setUpMail(api);
  show(api, editor());
  const notify = await screen.findByRole('region', { name: 'Notify me' });
  expect(within(notify).getByText(BY_EMAIL)).toBeInTheDocument();
  expect(within(notify).getByText(BY_EMAIL).closest('[data-tone]')).toHaveAttribute(
    'data-tone',
    'info',
  );
  expect(within(notify).getByRole('link', { name: LINK })).toBeInTheDocument();
  expect(sentence()).toHaveTextContent('Notifies me.');
});

test('a filter by e-mail alone says that e-mail is not set up, and nothing of devices', async () => {
  const { api } = server();
  await api.putDelivery({
    channels: { normal: ['email'], important: ['email'], critical: ['email'] },
  });
  show(api, editor());
  await waitFor(() => {
    expect(sentence()).toHaveTextContent('Does not notify me. E-mail is not set up.');
  });
  expect(anyLine()).toBeNull();
});

test.each([
  ['beside the list, the list says it', 1440],
  ['over the list, the panel says it too', 375],
])('the Notifications tab says it over the rows; with a row opened %s', async (_, width) => {
  stubViewportWidth(width);
  const { api } = server();
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  const user = show(api, <NotificationsList devices={[]} />);
  const row = await screen.findByRole('button', { name: /^Gate cars/ });
  expect(screen.getAllByText(WORDS)).toHaveLength(1);

  await user.click(row);
  if (width === 1440) {
    expect(await screen.findByRole('button', { name: 'Send a test' })).toBeInTheDocument();
    expect(screen.getAllByText(WORDS)).toHaveLength(1);
  } else {
    const panel = await screen.findByRole('dialog', { name: 'Gate cars' });
    expect(await within(panel).findByText(WORDS)).toBeInTheDocument();
  }
});

test('a row opened while it is off has the line already, so the switch pressed does not move', async () => {
  stubViewportWidth(375);
  const { api } = server();
  await made(api);
  const user = show(api, <NotificationsList devices={[]} />);
  await user.click(await screen.findByRole('button', { name: /^Gate cars/ }));
  const panel = await screen.findByRole('dialog', { name: 'Gate cars' });
  expect(within(panel).getByRole('switch', { name: 'Notify me' })).not.toBeChecked();
  expect(await within(panel).findByText(WORDS)).toBeInTheDocument();
});

test.each([
  ['normal', 0],
  ['critical', 1],
] as const)(
  'a row that is off is judged by the level its filter goes at: %s',
  async (level, lines) => {
    const { api } = server();
    await api.putDelivery({
      channels: { normal: ['email'], important: ['email'], critical: ['push'] },
    });
    const { id } = await api.createFilter({
      name: 'Back gate',
      visibility: 'public',
      conditions: { version: 1, all: [] },
    });
    await api.addFilterRule(id, { kind: 'urgency', params: { level } });
    show(api, <NotificationsList devices={[]} />);
    expect(await screen.findByRole('button', { name: /^Back gate/ })).toBeInTheDocument();
    expect(screen.queryAllByText(WORDS)).toHaveLength(lines);
  },
);

test("a filter's urgency set in its editor is asked for again by the lists that judge a row by it", async () => {
  const { api } = server();
  const gate = await api.createFilter({
    name: 'Back gate',
    visibility: 'public',
    conditions: { version: 1, all: [] },
  });
  const onChanged = vi.fn();
  const user = show(
    api,
    <FilterEditor
      filter={gate}
      cameras={[{ id: 'gate', name: 'Gate' }]}
      search={{ cameras: [], sources: [], types: [] }}
      onSavedAs={vi.fn()}
      onChanged={onChanged}
      onDeleted={vi.fn()}
    />,
  );
  await user.click(await screen.findByRole('radio', { name: 'Critical' }));
  await waitFor(() => {
    expect(onChanged).toHaveBeenCalled();
  });
});

test("an urgency set at once keeps the editor's other changes as the filter is read again", async () => {
  const { api } = server();
  const gate = await api.createFilter({
    name: 'Back gate',
    visibility: 'public',
    conditions: { version: 1, all: [] },
  });
  const readAgain = vi.fn();
  function Page() {
    const [filter, setFilter] = useState(gate);
    return (
      <FilterEditor
        filter={filter}
        cameras={[{ id: 'gate', name: 'Gate' }]}
        search={{ cameras: [], sources: [], types: [] }}
        onSavedAs={vi.fn()}
        onChanged={() => {
          void api.listFilters().then(({ filters }) => {
            const again = filters.find(({ id }) => id === gate.id);
            if (again) setFilter(again);
            readAgain(again?.urgency);
          });
        }}
        onDeleted={vi.fn()}
      />
    );
  }
  const user = show(api, <Page />);
  await user.type(await screen.findByRole('textbox', { name: 'Name' }), ' at night');
  await user.click(await screen.findByRole('radio', { name: 'Critical' }));
  await waitFor(() => {
    expect(readAgain).toHaveBeenCalledWith('critical');
  });
  expect(screen.getByRole('textbox', { name: 'Name' })).toHaveValue('Back gate at night');
});

test("a camera's Notifications tab says it over its rows", async () => {
  const { api } = server();
  const gate = (await api.listDevices()).find((one) => one.id === 'gate');
  if (gate === undefined) throw new Error('no gate');
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(api, <CameraNotificationRows device={gate} />);
  expect(await screen.findByRole('list', { name: 'Mine' })).toBeInTheDocument();
  expect(screen.getAllByText(WORDS)).toHaveLength(1);
  expect(screen.getByRole('link', { name: LINK })).toBeInTheDocument();
});

test('the last device removed in Preferences is known at once wherever Notify me is on', async () => {
  const { api, asked } = server();
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  await addDevice(api);
  const user = show(
    api,
    <>
      <PushDevicesCard />
      {card(id)}
    </>,
  );
  await notifyRead();
  const remove = await screen.findByRole('button', { name: 'Remove Chrome on Android' });
  expect(anyLine()).toBeNull();

  await user.click(remove);

  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  expect(asked.filter((route) => route === `GET ${DEVICES}`)).toHaveLength(1);
});
