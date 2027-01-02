import { cleanup, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { InviteAccept } from './InviteAccept';

afterEach(() => {
  cleanup();
  window.location.hash = '';
  sessionStorage.clear();
});

beforeEach(() => {
  window.location.hash = '';
  sessionStorage.clear();
});

/** The mocked box with an invited user; the token is read from the link the box made. */
async function inviteFor(box: ReturnType<typeof createMockControlPlane>, name: string) {
  const client = createApiClient({ fetch: box.fetch });
  const created = await client.createUser({
    name,
    level: 'viewOnly',
    viewScope: { kind: 'allExcept', cameras: [] },
  });
  const link = created.invite?.link ?? '';
  return link.slice(link.indexOf('#'));
}

function renderInvite(box: ReturnType<typeof createMockControlPlane>) {
  const requests: string[] = [];
  const fetch: Fetch = (input, init) => {
    requests.push(
      `${init?.method ?? 'GET'} ${input} ${typeof init?.body === 'string' ? init.body : ''}`,
    );
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <InviteAccept />
    </ApiContext>,
  );
  return { requests };
}

test('the invite page sets a password and signs in', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = await inviteFor(box, 'Cleo');
  renderInvite(box);
  const user = userEvent.setup();

  expect(
    await screen.findByText('Welcome, Cleo. Choose a password for Bullseye.'),
  ).toBeInTheDocument();
  await user.type(screen.getByLabelText('Password'), 'a-made-up-secret-1');
  await user.type(screen.getByLabelText('Password again'), 'a-made-up-secret-1');
  await user.click(screen.getByRole('button', { name: 'Set password' }));

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  // The box now has the new user signed in.
  const session = await createApiClient({ fetch: box.fetch }).getSession();
  expect(session.me?.name).toBe('Cleo');
});

test('two passwords that differ are refused before anything is sent', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = await inviteFor(box, 'Cleo');
  const { requests } = renderInvite(box);
  const user = userEvent.setup();

  await screen.findByRole('form', { name: 'Choose a password' });
  await user.type(screen.getByLabelText('Password'), 'a-made-up-secret-1');
  await user.type(screen.getByLabelText('Password again'), 'another-secret-22');
  await user.click(screen.getByRole('button', { name: 'Set password' }));

  expect(await screen.findByText('The two passwords differ.')).toBeInTheDocument();
  expect(requests.filter((request) => request.includes('accept'))).toEqual([]);
});

test('a password the box refuses is shown under the field', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = await inviteFor(box, 'Cleo');
  renderInvite(box);
  const user = userEvent.setup();

  await screen.findByRole('form', { name: 'Choose a password' });
  await user.type(screen.getByLabelText('Password'), 'short');
  await user.type(screen.getByLabelText('Password again'), 'short');
  await user.click(screen.getByRole('button', { name: 'Set password' }));

  expect(await screen.findByText(/at least 10 characters/)).toBeInTheDocument();
  expect(window.location.hash).not.toBe('#/live');
});

test('an expired invite says so', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = '#/invite/not-a-token';
  renderInvite(box);

  expect(
    await screen.findByText(
      'This invite has expired or was already used. Ask your admin for a new one.',
    ),
  ).toBeInTheDocument();
  expect(screen.queryByRole('form')).not.toBeInTheDocument();
});

test('an address with no token says the same', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = '#/invite';
  const { requests } = renderInvite(box);

  expect(await screen.findByText(/expired or was already used/)).toBeInTheDocument();
  expect(requests).toEqual([]);
});

test('an invite used once cannot be used again', async () => {
  const box = createMockControlPlane(Date.now(), {});
  const hash = await inviteFor(box, 'Cleo');
  window.location.hash = hash;
  renderInvite(box);
  const user = userEvent.setup();
  await screen.findByRole('form', { name: 'Choose a password' });
  await user.type(screen.getByLabelText('Password'), 'a-made-up-secret-1');
  await user.type(screen.getByLabelText('Password again'), 'a-made-up-secret-1');
  await user.click(screen.getByRole('button', { name: 'Set password' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });

  cleanup();
  window.location.hash = hash;
  renderInvite(box);
  expect(await screen.findByText(/expired or was already used/)).toBeInTheDocument();
});

test('the invite token leaves the address bar', async () => {
  const box = createMockControlPlane(Date.now(), {});
  const hash = await inviteFor(box, 'Cleo');
  const token = hash.slice(hash.lastIndexOf('/') + 1);
  window.location.hash = hash;
  const { requests } = renderInvite(box);

  await screen.findByRole('form', { name: 'Choose a password' });
  expect(window.location.hash).toBe('#/invite');
  expect(window.location.href).not.toContain(token);
  const user = userEvent.setup();
  await user.type(screen.getByLabelText('Password'), 'a-made-up-secret-1');
  await user.type(screen.getByLabelText('Password again'), 'a-made-up-secret-1');
  await user.click(screen.getByRole('button', { name: 'Set password' }));
  await waitFor(() => {
    expect(requests.some((request) => request.includes('invites/accept'))).toBe(true);
  });
  // The token is in a request body, never in a path or a query.
  for (const request of requests) expect(request.split(' ')[1]).not.toContain(token);
  expect(requests.filter((request) => request.startsWith('POST api/v1/invites/'))).toHaveLength(
    requests.length,
  );
});

test('a reload of the invite page still finds the invite, though the address dropped the token', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = await inviteFor(box, 'Cleo');
  renderInvite(box);
  expect(
    await screen.findByText('Welcome, Cleo. Choose a password for Bullseye.'),
  ).toBeInTheDocument();
  expect(window.location.hash).toBe('#/invite');

  // The reload: the page is drawn again from the bare address.
  cleanup();
  renderInvite(box);
  expect(
    await screen.findByText('Welcome, Cleo. Choose a password for Bullseye.'),
  ).toBeInTheDocument();
});

test('Set password is busy while it is sent, and stays on, so it keeps the focus', async () => {
  const box = createMockControlPlane(Date.now(), {});
  window.location.hash = await inviteFor(box, 'Cleo');
  const api = createApiClient({ fetch: box.fetch });
  render(
    <ApiContext value={{ ...api, acceptInvite: () => new Promise(() => undefined) }}>
      <InviteAccept />
    </ApiContext>,
  );
  const user = userEvent.setup();
  await user.type(await screen.findByLabelText('Password'), 'a-made-up-secret-1');
  await user.type(screen.getByLabelText('Password again'), 'a-made-up-secret-1');
  const send = screen.getByRole('button', { name: 'Set password' });
  await user.click(send);
  expect(send).toBeEnabled();
  expect(send).toHaveAttribute('aria-busy', 'true');
  expect(send).toHaveFocus();
});
