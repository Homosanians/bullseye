import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { UserRound } from 'lucide-react';
import type { ReactNode } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient, type ApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { NotificationsList } from '../screens/events/NotificationsTab';
import { CameraNotificationRows } from '../screens/settings/CameraNotifications';
import { PushDevicesCard } from '../screens/settings/NotificationsSection';
import { AsAdmin } from '../test/asAdmin';
import { stubViewportWidth } from '../test/viewport';
import { FilterEditor, newFilterDraft } from './FilterEditor';
import { ListCard } from './ListCard';

/*
 * Notify me is on, its notices go by push, and no device of mine is set up: nothing would come. Every
 * place that says Notify me says so in one line, with the way to set a device up. The mock starts with
 * no device, each level by push and e-mail.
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
  return { api: createApiClient({ fetch }), asked };
}

const made = (api: ApiClient, name = 'Gate cars') =>
  api.createFilter({ name, visibility: 'private', conditions: { version: 1, all: [] } });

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
  expect(screen.queryByText(WORDS)).toBeNull();

  await user.click(notify);

  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  expect(screen.getByRole('link', { name: LINK })).toHaveAttribute('href', '#/preferences/device');

  await user.click(notify);
  await waitFor(() => {
    expect(screen.queryByText(WORDS)).toBeNull();
  });
});

test('another device of mine is enough: nothing is said of this one', async () => {
  const { api, asked } = server();
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  await addDevice(api);
  show(api, card(id));
  await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(asked).toContain(`GET ${DEVICES}`);
  expect(screen.queryByText(WORDS)).toBeNull();
});

test('a list that tells me by e-mail alone needs no device', async () => {
  const { api } = server();
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: ['email'], nudge: 0 });
  show(api, card(id));
  await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(screen.queryByText(WORDS)).toBeNull();
});

test('devices that could not be read are not said to be none', async () => {
  const { api } = server({ [`GET ${DEVICES}`]: () => new Response('', { status: 500 }) });
  const { id } = await made(api);
  await api.putMyFilterSubscription(id, { channels: null, nudge: 0 });
  show(api, card(id));
  await notifyRead();
  expect(await screen.findByText('Person A')).toBeInTheDocument();
  expect(screen.queryByText(WORDS)).toBeNull();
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
  expect(screen.queryByText(WORDS)).toBeNull();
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
  expect(screen.queryByText(WORDS)).toBeNull();
});

test('a filter that also goes by e-mail still notifies me, and says what push lacks', async () => {
  const { api } = server();
  show(api, editor());
  const notify = await screen.findByRole('region', { name: 'Notify me' });
  expect(within(notify).getByText(WORDS)).toBeInTheDocument();
  expect(sentence()).toHaveTextContent('Notifies me.');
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
  expect(screen.queryByText(WORDS)).toBeNull();

  await user.click(remove);

  expect(await screen.findByText(WORDS)).toBeInTheDocument();
  expect(asked.filter((route) => route === `GET ${DEVICES}`)).toHaveLength(1);
});
