import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Me } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { MySubscriptionsCard, NoticeLogCard, OthersSubscriptionsCard } from './NotificationsTab';

vi.setConfig({ testTimeout: 20_000 });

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

test('my subscriptions: the system filters first, each editable in place, then my filters', async () => {
  const harness = setup();
  // A subscription to a public filter, made from its Notify me.
  const filters = await harness.api.listFilters();
  const gate = filters.filters.find((filter) => filter.name === 'Gate');
  if (!gate) throw new Error('no Gate filter');
  await harness.api.putMyFilterSubscription(gate.id, { channels: ['email'], level: 'important' });
  const { container } = show(<MySubscriptionsCard />, harness);
  const user = userEvent.setup();

  const system = await screen.findByRole('list', { name: 'System notices' });
  const rows = within(system).getAllByRole('listitem');
  expect(rows[0]).toHaveTextContent('Camera offline');
  expect(rows[0]).toHaveTextContent('Off');
  const mine = await screen.findByRole('list', { name: "My filters' subscriptions" });
  expect(within(mine).getByRole('link', { name: 'Gate' })).toHaveAttribute(
    'href',
    `#/events?filter=${gate.id}`,
  );
  expect(mine).toHaveTextContent('E-mail, important');
  // The system list comes before mine.
  expect(container.textContent.indexOf('Camera offline')).toBeLessThan(
    container.textContent.indexOf('Gate'),
  );

  // Camera offline on, by push, in place.
  await user.click(within(rows[0] as HTMLElement).getByRole('button', { name: 'Notify me' }));
  await user.click(within(rows[0] as HTMLElement).getByRole('button', { name: 'Notify me' }));
  await waitFor(() => {
    expect(rows[0]).toHaveTextContent('Push, normal');
  });
});

test('no matrix: the old What to notify is gone', async () => {
  show(<MySubscriptionsCard />, setup());
  await screen.findByRole('list', { name: 'System notices' });
  expect(screen.queryByRole('heading', { name: 'What to notify' })).toBeNull();
});

test('an admin sets subscriptions of others, per user', async () => {
  const harness = setup();
  show(<OthersSubscriptionsCard />, harness);
  const user = userEvent.setup();
  await screen.findByRole('combobox', { name: 'User' });
  await chooseOption('User', 'Ann', user);
  await chooseOption('Subscribe them to', 'Gate', user);
  await user.click(screen.getByRole('radio', { name: 'Critical' }));
  await user.click(screen.getByRole('button', { name: 'Subscribe them' }));
  const theirs = await screen.findByRole('list', { name: 'Their subscriptions' });
  await waitFor(() => {
    expect(theirs).toHaveTextContent('Push, critical · set by an administrator');
  });
  const listed = await harness.api.listSubscriptions({ user: 'ann' });
  expect(listed.map((one) => [one.level, one.setBy])).toEqual([['critical', 'admin']]);
});

test('a viewer has no subscriptions of others', async () => {
  show(<OthersSubscriptionsCard />, setup('view'));
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(screen.queryByRole('combobox', { name: 'User' })).toBeNull();
});

test('notices sent show the filter, its revision, the channel, the level and the result', async () => {
  const harness = setup();
  const filters = await harness.api.listFilters();
  const all = filters.filters.find((filter) => filter.builtIn === 'all_events');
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
