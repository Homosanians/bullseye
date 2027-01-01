import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { UserRound } from 'lucide-react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { FilterSubscription } from '../api/types';
import { AsAdmin } from '../test/asAdmin';
import { stubViewportWidth } from '../test/viewport';
import { ListCard, type ListCardProps } from './ListCard';

/*
 * The card of a list that notifies through its own filter (a face list, a plate list): who is on it,
 * whether it notifies me, and its commands behind "⋯". At 375 px (a phone).
 */

beforeEach(() => {
  stubViewportWidth(375);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.location.hash = '';
});

async function box() {
  const mock = createMockControlPlane(Date.now());
  const api = createApiClient({ fetch: (input, init) => mock.fetch(input, init) });
  const { id } = await api.createFilter({
    name: 'Staff',
    visibility: 'public',
    conditions: { version: 1, all: [] },
  });
  return { api, id };
}

function renderCard(api: ApiClient, filterId: string | null, props: Partial<ListCardProps> = {}) {
  const user = userEvent.setup();
  render(
    <ApiContext value={api}>
      <AsAdmin>
        <ListCard
          name="Staff"
          filterId={filterId}
          size="2 people"
          members={[
            { id: 'a', name: 'Person A' },
            { id: 'b', name: 'Person B' },
          ]}
          membersLabel="On Staff"
          empty="No one on this list yet"
          emptyIcon={UserRound}
          {...props}
        />
      </AsAdmin>
    </ApiContext>,
  );
  return user;
}

const notify = () => screen.findByRole('switch', { name: 'Notify me' });

/** The switch once my subscription is read: until then it stands there off and disabled. */
async function notifyRead() {
  await waitFor(async () => {
    expect(await notify()).toBeEnabled();
  });
  return notify();
}

test('the switch follows the list and leaves it, at once and for me', async () => {
  const { api, id } = await box();
  const user = renderCard(api, id);
  expect(await notifyRead()).not.toBeChecked();

  await user.click(await notify());
  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(id)).not.toBeNull();
  });
  expect(await notify()).toBeChecked();

  await user.click(await notify());
  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(id)).toBeNull();
  });
  expect(await notify()).not.toBeChecked();
});

test('switched off and on again, my own channels and break are as they were', async () => {
  const { api, id } = await box();
  await api.putMyFilterSubscription(id, { channels: ['email'], nudge: 1, breakSeconds: 600 });
  const user = renderCard(api, id);

  await user.click(await notifyRead());
  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(id)).toBeNull();
  });
  await user.click(await notify());

  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(id)).toMatchObject({
      channels: ['email'],
      followsLevel: false,
      nudge: 1,
      breakSeconds: 600,
    });
  });
});

test('a refused change puts the switch back and says why on it', async () => {
  const { api, id } = await box();
  const refusing: ApiClient = {
    ...api,
    putMyFilterSubscription: () =>
      Promise.reject(
        new ApiError({ type: 'about:blank', title: 'The server is busy.', status: 503 }),
      ),
  };
  const user = renderCard(refusing, id);

  await user.click(await notifyRead());

  await waitFor(async () => {
    expect(await notify()).toHaveAttribute('title', expect.stringContaining('The server is busy.'));
  });
  expect(await notify()).not.toBeChecked();
});

test('a subscription an administrator set that may not be left is on, off limits and says so', async () => {
  const { api, id } = await box();
  const own = await api.putMyFilterSubscription(id, { channels: null });
  const set: FilterSubscription = {
    ...own,
    setBy: 'admin',
    policy: 'mandatory',
    mayLeave: false,
  };
  renderCard(
    {
      ...api,
      readMyFilterSubscription: () => Promise.resolve({ subscription: set, urgency: 'normal' }),
    },
    id,
  );

  await waitFor(async () => {
    expect(await notify()).toBeChecked();
  });
  expect(await notify()).toBeDisabled();
  expect(
    screen.getByText('An administrator set this subscription and it may not be left.'),
  ).toBeInTheDocument();
});

test('a paused subscription says until when, so the switch never promises a notice that will not come', async () => {
  const { api, id } = await box();
  await api.putMyFilterSubscription(id, {
    channels: null,
    pausedUntil: new Date(Date.now() + 8 * 3_600_000).toISOString(),
  });
  renderCard(api, id);

  expect(await notifyRead()).toBeChecked();
  expect(screen.getByText(/^Paused until /)).toBeInTheDocument();
});

test('the commands wait behind the button, its filter first, and deleting asks', async () => {
  const { api, id } = await box();
  const rename = vi.fn();
  const remove = vi.fn(() => Promise.resolve());
  const user = renderCard(api, id, {
    commands: [{ value: 'rename', label: 'Rename', onChoose: rename }],
    remove: { title: 'Delete Staff', body: 'Its people stay enrolled.', onConfirm: remove },
  });
  const card = screen.getByRole('region', { name: 'Staff' });
  expect(within(card).queryByText('Rename')).toBeNull();
  expect(within(card).queryByText('Delete')).toBeNull();

  const open = async () => {
    await user.click(within(card).getByRole('button', { name: 'More for Staff' }));
    return screen.findByRole('menu', { name: 'More for Staff' });
  };
  const items = within(await open())
    .getAllByRole('menuitem')
    .map((one) => one.textContent);
  expect(items).toEqual(['Open its filter', 'Rename', 'Delete']);
  await user.click(screen.getByRole('menuitem', { name: 'Rename' }));
  expect(rename).toHaveBeenCalledOnce();

  await open();
  await user.click(screen.getByRole('menuitem', { name: 'Delete' }));
  const confirm = await screen.findByRole('dialog', { name: 'Delete Staff' });
  expect(remove).not.toHaveBeenCalled();
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).toBeNull();
  });
  expect(remove).toHaveBeenCalledOnce();

  await open();
  await user.click(screen.getByRole('menuitem', { name: 'Open its filter' }));
  expect(window.location.hash).toContain(id);
});

test('a refused delete keeps the question open, the reason on its button', async () => {
  const { api, id } = await box();
  const user = renderCard(api, id, {
    remove: {
      title: 'Delete Staff',
      body: 'Its people stay enrolled.',
      onConfirm: () =>
        Promise.reject(
          new ApiError({ type: 'about:blank', title: 'The server is busy.', status: 503 }),
        ),
    },
  });
  await user.click(screen.getByRole('button', { name: 'More for Staff' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
  const confirm = await screen.findByRole('dialog', { name: 'Delete Staff' });
  await user.click(within(confirm).getByRole('button', { name: 'Delete' }));

  await waitFor(() => {
    expect(within(confirm).getByRole('button', { name: 'Delete' })).toHaveAttribute(
      'title',
      expect.stringContaining('The server is busy.'),
    );
  });
});

test('an empty list says so once, with the one way to begin', async () => {
  const { api, id } = await box();
  const add = vi.fn();
  const user = renderCard(api, id, {
    size: '0 people',
    members: [],
    add: { label: 'Add a person', onClick: add },
  });

  // Drawn once what the switch says over it is known, so that it never moves.
  expect(await screen.findByText('No one on this list yet')).toBeInTheDocument();
  expect(screen.queryByText('0 people')).toBeNull();
  await user.click(screen.getByRole('button', { name: 'Add a person' }));
  expect(add).toHaveBeenCalledOnce();
});

test('a reader takes no one off, adds no one and deletes nothing, but may follow the list', async () => {
  const { api, id } = await box();
  const user = renderCard(api, id);
  expect(await notifyRead()).toBeEnabled();
  expect(screen.queryByRole('button', { name: /Remove|Add/ })).toBeNull();
  await user.click(screen.getByRole('button', { name: 'More for Staff' }));
  expect(
    within(await screen.findByRole('menu'))
      .getAllByRole('menuitem')
      .map((one) => one.textContent),
  ).toEqual(['Open its filter']);
});

const busy = () => new ApiError({ type: 'about:blank', title: 'The server is busy.', status: 503 });

test('members that could not be read are not an empty list: the count stays, with a way to read them again', async () => {
  const { api, id } = await box();
  const again = vi.fn();
  const user = renderCard(api, id, {
    size: '3 people',
    members: null,
    unread: { error: busy(), onRetry: again },
    add: { label: 'Add a person', onClick: vi.fn() },
  });

  expect(screen.getByText('3 people')).toBeInTheDocument();
  expect(screen.queryByText('No one on this list yet')).toBeNull();
  expect(screen.getByText('The list could not be read.')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  expect(again).toHaveBeenCalledOnce();
});

test('a list whose filter was deleted says it notifies no one and when that ends, and leads nowhere', async () => {
  const { api } = await box();
  renderCard(api, 'deleted-filter');

  expect(
    await screen.findByText(
      'Its filter was deleted, so this list notifies no one. It comes back when Bullseye restarts.',
    ),
  ).toBeInTheDocument();
  expect(screen.queryByRole('switch')).toBeNull();
  expect(screen.queryByRole('button', { name: 'More for Staff' })).toBeNull();
});

test('a subscription that could not be read is read again from the card', async () => {
  const { api, id } = await box();
  let refuse = true;
  const user = renderCard(
    {
      ...api,
      readMyFilterSubscription: (filterId) =>
        refuse ? Promise.reject(busy()) : api.readMyFilterSubscription(filterId),
    },
    id,
  );
  await screen.findByText('Your subscription could not be read.');
  expect(await notify()).toBeDisabled();

  refuse = false;
  await user.click(screen.getByRole('button', { name: 'Try again' }));
  await waitFor(async () => {
    expect(await notify()).toBeEnabled();
  });
});

test('left on another device already, switching off here is not an error', async () => {
  const { api, id } = await box();
  await api.putMyFilterSubscription(id, { channels: null });
  const user = renderCard(api, id);
  expect(await notifyRead()).toBeChecked();
  await api.leaveMyFilterSubscription(id);

  await user.click(await notify());

  await waitFor(async () => {
    expect(await notify()).toBeEnabled();
    expect(await notify()).not.toBeChecked();
  });
  expect(await notify()).not.toHaveAttribute('title');
});

test('a pause that ended while it was off does not come back with it', async () => {
  const { api, id } = await box();
  await api.putMyFilterSubscription(id, {
    channels: null,
    pausedUntil: new Date(Date.now() + 300).toISOString(),
  });
  const sent = vi.fn(api.putMyFilterSubscription.bind(api));
  const user = renderCard({ ...api, putMyFilterSubscription: sent }, id);
  await user.click(await notifyRead());
  await waitFor(async () => {
    expect(await api.getMyFilterSubscription(id)).toBeNull();
  });
  await new Promise((done) => setTimeout(done, 350));

  await user.click(await notify());
  await waitFor(() => {
    expect(sent).toHaveBeenCalledOnce();
  });
  expect(sent.mock.calls[0]?.[1]).toMatchObject({ pausedUntil: null });
});

test('a subscription that may not be left still says that it is paused', async () => {
  const { api, id } = await box();
  const own = await api.putMyFilterSubscription(id, {
    channels: null,
    pausedUntil: new Date(Date.now() + 8 * 3_600_000).toISOString(),
  });
  const set: FilterSubscription = { ...own, setBy: 'admin', policy: 'mandatory', mayLeave: false };
  renderCard(
    {
      ...api,
      readMyFilterSubscription: () => Promise.resolve({ subscription: set, urgency: 'normal' }),
    },
    id,
  );
  await notify();
  expect(screen.getByText(/^Paused until /)).toBeInTheDocument();
  expect(screen.getByText(/may not be left/)).toBeInTheDocument();
});

test('a refused delete is read out inside its question, and asked anew it carries no old mark', async () => {
  const { api, id } = await box();
  const user = renderCard(api, id, {
    remove: {
      title: 'Delete Staff',
      body: 'Its people stay.',
      onConfirm: () => Promise.reject(busy()),
    },
  });
  const ask = async () => {
    await user.click(screen.getByRole('button', { name: 'More for Staff' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
    return screen.findByRole('dialog', { name: 'Delete Staff' });
  };
  const question = await ask();
  await user.click(within(question).getByRole('button', { name: 'Delete' }));
  expect(
    await within(question).findByText('Delete was not changed. The server is busy.'),
  ).toBeInTheDocument();
  await user.click(within(question).getByRole('button', { name: 'Cancel' }));

  expect(within(await ask()).getByRole('button', { name: 'Delete' })).not.toHaveAttribute('title');
});

test('a delete refused after Cancel asks again with the reason, so it is never lost', async () => {
  const { api, id } = await box();
  let refuse: (why: Error) => void = () => undefined;
  const user = renderCard(api, id, {
    remove: {
      title: 'Delete Staff',
      body: 'Its people stay.',
      onConfirm: () =>
        new Promise((_, reject) => {
          refuse = reject;
        }),
    },
  });
  await user.click(screen.getByRole('button', { name: 'More for Staff' }));
  await user.click(await screen.findByRole('menuitem', { name: 'Delete' }));
  const question = await screen.findByRole('dialog', { name: 'Delete Staff' });
  await user.click(within(question).getByRole('button', { name: 'Delete' }));
  await user.click(within(question).getByRole('button', { name: 'Cancel' }));
  expect(screen.queryByRole('dialog')).toBeNull();

  refuse(busy());
  const again = await screen.findByRole('dialog', { name: 'Delete Staff' });
  expect(within(again).getByRole('button', { name: 'Delete' })).toHaveAttribute(
    'title',
    expect.stringContaining('The server is busy.'),
  );
});

test('the first member added leaves the focus on the way to add the next', async () => {
  const { api } = await box();
  const card = (members: ListCardProps['members']) => (
    <ApiContext value={api}>
      <ListCard
        name="Staff"
        filterId={null}
        size="1 person"
        members={members}
        membersLabel="On Staff"
        empty="No one on this list yet"
        emptyIcon={UserRound}
        add={{ label: 'Add a person', onClick: vi.fn() }}
      />
    </ApiContext>
  );
  const { rerender } = render(card([]));
  screen.getByRole('button', { name: 'Add a person' }).focus();
  rerender(card([{ id: 'a', name: 'Person A' }]));
  expect(screen.getByRole('button', { name: 'Add a person' })).toHaveFocus();
});
