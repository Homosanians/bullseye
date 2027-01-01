import { act, fireEvent, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane, type MockOptions } from '../../api/mock';
import type { AccessToken, Me, UserCreated } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { chooseOption } from '../../test/chooseOption';
import { Settings } from '../Settings';
import { NOTE_DELETE } from './PermissionTree';
import { UsersSection } from './UsersSection';

beforeEach(() => {
  window.location.hash = '#/settings/users';
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

/** The users page against the mocked box, with every request noted. */
function renderUsers(
  intercept?: (method: string, url: string, answer: Response) => Promise<Response>,
  options: MockOptions = {},
) {
  const box = createMockControlPlane(Date.now(), options);
  const requests: string[] = [];
  const fetch: Fetch = async (input, init) => {
    const method = init?.method ?? 'GET';
    requests.push(`${method} ${input}`);
    const answer = await box.fetch(input, init);
    return intercept ? intercept(method, input, answer) : answer;
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <UsersSection />
    </ApiContext>,
  );
  return { box, requests };
}

async function openRow(user: ReturnType<typeof userEvent.setup>, name: string) {
  const table = await screen.findByRole('table', { name: 'Users' });
  await user.click(await within(table).findByRole('button', { name: new RegExp(`^${name}`) }));
  return screen.findByRole('form', { name: `User ${name}` });
}

const box = (form: HTMLElement, name: string) =>
  within(form).getByRole<HTMLInputElement>('checkbox', { name });

test('the users table lists every user with level, status and cameras', async () => {
  renderUsers();
  const table = await screen.findByRole('table', { name: 'Users' });
  await within(table).findByRole('button', { name: 'Ann' });
  const rows = within(table).getAllByRole('row');
  // The header, then by name: Admin, Ann, Ben.
  expect(rows).toHaveLength(4);
  const [admin, ann, ben] = rows.slice(1).map((row) => within(row).getAllByRole('cell'));
  expect(admin?.map((cell) => cell.textContent)).toEqual([
    'A',
    'AdminYou',
    'Active',
    'admin@example.com',
    'Just now',
    'Full',
    'All',
  ]);
  expect(ann?.map((cell) => cell.textContent)).toEqual([
    'A',
    'Ann',
    'Active',
    'ann@example.com',
    '2 hours ago',
    'View only',
    'All',
  ]);
  expect(ben?.map((cell) => cell.textContent)).toEqual([
    'B',
    'Ben',
    'Active',
    'None',
    '1 day ago',
    'Live only',
    '1 camera',
  ]);
  expect(screen.getByRole('button', { name: 'Add user' })).toBeInTheDocument();
});

test('choosing custom reveals the permission tree, and ticking playback download ticks playback and live', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ben');
  expect(within(form).queryByRole('group', { name: 'Permissions' })).not.toBeInTheDocument();

  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  const tree = within(form).getByRole('group', { name: 'Permissions' });
  // Ben holds Live only: only Live is ticked.
  expect(box(tree, 'Live').checked).toBe(true);
  expect(box(tree, 'Playback').checked).toBe(false);

  await user.click(box(tree, 'Playback download'));
  expect(box(tree, 'Playback download').checked).toBe(true);
  expect(box(tree, 'Playback').checked).toBe(true);
  expect(box(tree, 'Live').checked).toBe(true);
  // A permission whose feature comes later says so behind its (i), never as text beside it.
  expect(
    within(tree).getByRole('button', { name: 'More about Delete footage' }),
  ).toHaveAccessibleDescription(NOTE_DELETE);
});

test('the permission tree shows talk under live and ticking it ticks live', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  const tree = within(form).getByRole('group', { name: 'Permissions' });
  await user.click(box(tree, 'Live'));
  expect(box(tree, 'Live').checked).toBe(false);
  expect(box(tree, 'Talk through the camera').checked).toBe(false);

  await user.click(box(tree, 'Talk through the camera'));
  expect(box(tree, 'Talk through the camera').checked).toBe(true);
  expect(box(tree, 'Live').checked).toBe(true);
  expect(box(tree, 'Playback').checked).toBe(false);
  expect(box(tree, 'Edit device settings').checked).toBe(false);
});

test('the permission tree has a move-the-camera row under live; view only leaves it off, and an admin may tick it', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  const tree = within(form).getByRole('group', { name: 'Permissions' });
  expect(box(tree, 'Move the camera (PTZ)').checked).toBe(false);

  await user.click(box(tree, 'Move the camera (PTZ)'));
  expect(box(tree, 'Move the camera (PTZ)').checked).toBe(true);
  expect(box(tree, 'Edit device settings').checked).toBe(false);

  await user.click(box(tree, 'Live'));
  expect(box(tree, 'Move the camera (PTZ)').checked).toBe(false);

  await user.click(within(form).getByRole('radio', { name: 'Full' }));
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  expect(
    box(within(form).getByRole('group', { name: 'Permissions' }), 'Move the camera (PTZ)').checked,
  ).toBe(true);
});

test('choosing view only or live only never gives talk, and full does', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  for (const [level, talks] of [
    ['View only', false],
    ['Live only', false],
    ['Full', true],
  ] as const) {
    await user.click(within(form).getByRole('radio', { name: level }));
    await user.click(within(form).getByRole('radio', { name: 'Custom' }));
    const tree = within(form).getByRole('group', { name: 'Permissions' });
    expect(box(tree, 'Talk through the camera').checked, level).toBe(talks);
  }
});

test('clearing live clears every permission under it', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  const tree = within(form).getByRole('group', { name: 'Permissions' });
  await user.click(box(tree, 'Remove device'));
  expect(box(tree, 'Edit device settings').checked).toBe(true);
  expect(box(tree, 'Playback download').checked).toBe(true);

  await user.click(box(tree, 'Live'));
  for (const name of [
    'Live',
    'Playback',
    'Playback download',
    'Delete footage',
    'Edit device settings',
    'Remove device',
    'Talk through the camera',
    'Move the camera (PTZ)',
  ]) {
    expect(box(tree, name).checked, name).toBe(false);
  }
});

test('the cameras they may change appear only with edit device settings', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  expect(within(form).getByRole('group', { name: 'Cameras they may watch' })).toBeInTheDocument();
  expect(
    within(form).queryByRole('group', { name: 'Cameras they may change' }),
  ).not.toBeInTheDocument();

  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  await user.click(
    box(within(form).getByRole('group', { name: 'Permissions' }), 'Edit device settings'),
  );
  expect(within(form).getByRole('group', { name: 'Cameras they may change' })).toBeInTheDocument();

  await user.click(
    box(within(form).getByRole('group', { name: 'Permissions' }), 'Edit device settings'),
  );
  expect(
    within(form).queryByRole('group', { name: 'Cameras they may change' }),
  ).not.toBeInTheDocument();
});

test('a full user is not asked which cameras they may watch', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Admin');
  expect(
    within(form).queryByRole('group', { name: 'Cameras they may watch' }),
  ).not.toBeInTheDocument();
});

test('creating a user with an invite shows the link once with a copy button', async () => {
  const { requests } = renderUsers();
  const user = userEvent.setup();
  const writeText = vi.spyOn(navigator.clipboard, 'writeText');
  await screen.findByRole('table', { name: 'Users' });

  await user.click(screen.getByRole('button', { name: 'Add user' }));
  const form = await screen.findByRole('form', { name: 'New user' });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), 'Cleo');
  await user.click(screen.getByRole('button', { name: 'Add and invite' }));

  const dialog = await screen.findByRole('dialog', { name: 'Invite link' });
  const link = within(dialog).getByRole<HTMLInputElement>('textbox', {
    name: 'Invite link',
  }).value;
  expect(link).toMatch(/\/#\/invite\/invite-token-/);
  // The box could not send it by e-mail, so the dialog does not say it did.
  expect(within(dialog).queryByText(/also sent/)).not.toBeInTheDocument();

  await user.click(within(dialog).getByRole('button', { name: 'Copy invite link' }));
  expect(writeText).toHaveBeenCalledWith(link);
  expect(
    await within(dialog).findByText('Copied', { selector: '[role="status"]' }),
  ).toBeInTheDocument();

  // Closed, it is gone, and the app never asked for an address with the token in it.
  await user.click(within(dialog).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(screen.queryByDisplayValue(link)).not.toBeInTheDocument();
  const token = link.slice(link.lastIndexOf('/') + 1);
  expect(requests.filter((request) => request.includes(token))).toEqual([]);
  // The new user is in the table as invited.
  const table = screen.getByRole('table', { name: 'Users' });
  expect(within(table).getByRole('button', { name: 'Cleo' })).toBeInTheDocument();
  await waitFor(() => {
    expect(within(table).getByText('Invited')).toBeInTheDocument();
  });
});

test('an invite the box also sent says to which address', async () => {
  renderUsers(async (method, url, answer) => {
    if (method !== 'POST' || url !== 'api/v1/users') return answer;
    const body = (await answer.json()) as UserCreated;
    return new Response(
      JSON.stringify({ ...body, invite: body.invite && { ...body.invite, emailed: true } }),
      { status: 201, headers: { 'Content-Type': 'application/json' } },
    );
  });
  const user = userEvent.setup();
  await screen.findByRole('table', { name: 'Users' });
  await user.click(screen.getByRole('button', { name: 'Add user' }));
  const form = await screen.findByRole('form', { name: 'New user' });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), 'Dora');
  await user.type(
    within(form).getByRole('textbox', { name: 'E-mail (optional)' }),
    'dora@example.com',
  );
  await user.click(screen.getByRole('button', { name: 'Add and invite' }));

  const dialog = await screen.findByRole('dialog', { name: 'Invite link' });
  expect(within(dialog).getByText('It was also sent to dora@example.com.')).toBeInTheDocument();
});

test('a first password is set for a new user, who must change it at first sign-in', async () => {
  const { requests } = renderUsers();
  const user = userEvent.setup();
  await screen.findByRole('table', { name: 'Users' });
  await user.click(screen.getByRole('button', { name: 'Add user' }));
  const form = await screen.findByRole('form', { name: 'New user' });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), 'Eli');
  await user.click(within(form).getByRole('radio', { name: 'Set a first password' }));
  expect(
    within(form).getByText('They must change it the first time they sign in.'),
  ).toBeInTheDocument();
  await user.type(within(form).getByLabelText('First password'), 'a-made-up-secret-1');
  await user.click(
    within(screen.getByRole('complementary', { name: 'Add user' })).getByRole('button', {
      name: 'Add user',
    }),
  );

  await waitFor(() => {
    expect(requests).toContain('POST api/v1/users');
  });
  expect(screen.queryByRole('dialog', { name: 'Invite link' })).not.toBeInTheDocument();
});

test("the last admin's panel explains why it cannot be demoted", async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Admin');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const ask = await screen.findByRole('dialog', { name: 'Take administrator rights from Admin?' });
  await user.click(within(ask).getByRole('button', { name: 'Save' }));

  expect(await screen.findByText('There must be at least one active admin.')).toBeInTheDocument();
  // The panel stays open, with the choice still made.
  expect(screen.getByRole('form', { name: 'User Admin' })).toBeInTheDocument();
});

test('sending an invite to someone who is active says it resets their password', async () => {
  const { requests } = renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Send reset link' }));
  const ask = await screen.findByRole('dialog', { name: 'Send an invite to reset the password' });
  expect(within(ask).getByText(/works as a password reset/)).toBeInTheDocument();
  expect(requests).not.toContain('POST api/v1/users/ann/invite');

  await user.click(within(ask).getByRole('button', { name: 'Send invite' }));
  expect(await screen.findByRole('dialog', { name: 'Invite link' })).toBeInTheDocument();
  expect(requests).toContain('POST api/v1/users/ann/invite');
});

test('setting a password says that the person must change it at first sign-in', async () => {
  const { requests } = renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Set password' }));
  const dialog = await screen.findByRole('dialog', { name: 'Set a password for Ann' });
  expect(
    within(dialog).getByText(/must change this password when they first sign in/),
  ).toBeInTheDocument();
  await user.type(within(dialog).getByLabelText('New password'), 'a-made-up-secret-1');
  await user.click(within(dialog).getByRole('button', { name: 'Set password' }));
  expect(
    await within(dialog).findByText(/must choose a new one the first time/),
  ).toBeInTheDocument();
  expect(requests).toContain('PUT api/v1/users/ann/password');
});

test('deleting a user asks first, and a disabled user can be enabled', async () => {
  renderUsers();
  const user = userEvent.setup();
  let form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Disable' })).getByRole('button', {
      name: 'Disable',
    }),
  );
  await waitFor(() => {
    expect(screen.queryByRole('form', { name: 'User Ann' })).not.toBeInTheDocument();
  });
  expect(
    within(screen.getByRole('table', { name: 'Users' })).getByText('Disabled'),
  ).toBeInTheDocument();

  form = await openRow(user, 'Ann');
  expect(within(form).getByRole('button', { name: 'Enable' })).toBeInTheDocument();
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Ann?' });
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  expect(screen.getByRole('form', { name: 'User Ann' })).toBeInTheDocument();
});

test('disabling waits for the server, and keeps what is not saved yet in the open panel', async () => {
  let answer = () => {};
  const held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  renderUsers(async (method, _url, sent) => {
    if (method === 'PATCH') await held;
    return sent;
  });
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  const ask = await screen.findByRole('dialog', { name: 'Disable' });
  await user.click(within(ask).getByRole('button', { name: 'Disable' }));

  // Nothing is done until the server says so: whoever sees the question go knows that it is.
  expect(ask).toBeInTheDocument();
  answer();
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(
    within(screen.getByRole('table', { name: 'Users' })).getByText('Disabled'),
  ).toBeInTheDocument();
  expect(screen.getByRole('form', { name: 'User Ann' })).toBe(form);
  expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();

  // Enabling again keeps it too.
  await user.click(within(form).getByRole('button', { name: 'Enable' }));
  expect(await within(form).findByRole('button', { name: 'Disable' })).toBeInTheDocument();
  expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
});

/** Holds the answer to one kind of request until `answer` is called. */
function holding(kind: string) {
  let answer = () => {};
  const held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  const intercept = async (method: string, _url: string, sent: Response) => {
    if (method === kind) await held;
    return sent;
  };
  return {
    intercept,
    answer: () => {
      answer();
    },
  };
}

test('Cancel leaves the password dialog, and then the panel, while an answer does not come', async () => {
  const { intercept } = holding('PUT');
  const patching = holding('PATCH');
  renderUsers(async (method, url, sent) =>
    patching.intercept(method, url, await intercept(method, url, sent)),
  );
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Set password' }));
  const dialog = await screen.findByRole('dialog', { name: 'Set a password for Ann' });
  await user.type(within(dialog).getByLabelText('New password'), 'a-made-up-secret-1');
  await user.click(within(dialog).getByRole('button', { name: 'Set password' }));
  expect(within(dialog).getByLabelText('New password')).toBeDisabled();
  await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
  expect(dialog).not.toBeInTheDocument();

  await user.type(within(form).getByLabelText('Name'), ' B');
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(save);
  expect(save).toHaveAttribute('aria-busy', 'true');
  await user.click(screen.getByRole('button', { name: 'Cancel' }));
  expect(form).not.toBeInTheDocument();
});

test('deleting waits for the server, and the person is gone once the question is', async () => {
  const { intercept, answer } = holding('DELETE');
  renderUsers(intercept);
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Ann?' });
  await user.click(within(ask).getByRole('button', { name: 'Delete' }));

  expect(ask).toBeInTheDocument();
  expect(within(ask).getByRole('button', { name: 'Delete' })).toHaveAttribute('aria-busy', 'true');
  answer();
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(screen.queryByRole('form', { name: 'User Ann' })).not.toBeInTheDocument();
  expect(
    within(screen.getByRole('table', { name: 'Users' })).queryByRole('button', { name: /^Ann/ }),
  ).not.toBeInTheDocument();
});

test('a user the server will not delete stays, and the panel says why', async () => {
  renderUsers((method, _url, sent) =>
    Promise.resolve(
      method === 'DELETE'
        ? Response.json(
            { type: 'about:blank', title: 'The server is busy', status: 503 },
            { status: 503 },
          )
        : sent,
    ),
  );
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Ann?' });
  await user.click(within(ask).getByRole('button', { name: 'Delete' }));

  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(screen.getByRole('form', { name: 'User Ann' })).toBe(form);
  expect(within(form).getByRole('alert')).toHaveTextContent('The server is busy');
  expect(
    within(screen.getByRole('table', { name: 'Users' })).getByRole('button', { name: /^Ann/ }),
  ).toBeInTheDocument();
});

test('sending an invite waits for the server, and the link then has the focus', async () => {
  const { intercept, answer } = holding('POST');
  renderUsers(intercept);
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Send reset link' }));
  const ask = await screen.findByRole('dialog', { name: 'Send an invite to reset the password' });
  await user.click(within(ask).getByRole('button', { name: 'Send invite' }));

  expect(ask).toBeInTheDocument();
  expect(within(ask).getByRole('button', { name: 'Send invite' })).toHaveAttribute(
    'aria-busy',
    'true',
  );
  answer();
  const invite = await screen.findByRole('dialog', { name: 'Invite link' });
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(invite).toContainElement(document.activeElement as HTMLElement);
});

test('a choice made while the server enables somebody stays in the panel too', async () => {
  let answer = () => {};
  let held = Promise.resolve();
  renderUsers(async (method, _url, sent) => {
    if (method === 'PATCH') await held;
    return sent;
  });
  const user = userEvent.setup();
  let form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  const ask = await screen.findByRole('dialog', { name: 'Disable' });
  await user.click(within(ask).getByRole('button', { name: 'Disable' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });

  held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Enable' }));
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  answer();

  await waitFor(() => {
    expect(
      within(screen.getByRole('table', { name: 'Users' })).queryByText('Disabled'),
    ).not.toBeInTheDocument();
  });
  expect(screen.getByRole('form', { name: 'User Ann' })).toBe(form);
  expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();
});

test('leaving after disabling asks about a choice that is not saved yet', async () => {
  const user = userEvent.setup();
  renderSettings(ADMIN_ME);
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  const disable = await screen.findByRole('dialog', { name: 'Disable' });
  await user.click(within(disable).getByRole('button', { name: 'Disable' }));
  await waitFor(() => {
    expect(disable).not.toBeInTheDocument();
  });
  await within(form).findByRole('button', { name: 'Enable' });

  act(() => {
    window.location.hash = '#/live';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });

  expect(
    await screen.findByRole('dialog', { name: 'Discard unsaved changes?' }),
  ).toBeInTheDocument();
});

test('a scope can be all, all except some cameras, or only some', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const scope = within(form).getByRole('group', { name: 'Cameras they may watch' });
  await user.click(within(scope).getByRole('radio', { name: 'Only' }));
  expect(
    within(scope).getByText('No camera is chosen, so they will see nothing.'),
  ).toBeInTheDocument();

  await chooseOption(/Add a camera to/, 'Porch', user);
  expect(within(scope).getByRole('button', { name: 'Remove Porch' })).toBeInTheDocument();
  expect(within(scope).queryByText(/will see nothing/)).not.toBeInTheDocument();
  await user.click(within(scope).getByRole('button', { name: 'Remove Porch' }));
  expect(within(scope).queryByRole('button', { name: /^Remove / })).not.toBeInTheDocument();
});

const LIVE_ONLY: Me = {
  id: 'ben',
  name: 'Ben',
  email: null,
  level: 'liveOnly',
  permissions: ['live'],
  isAdmin: false,
  mustChangePassword: false,
};

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

function renderSettings(me: Me) {
  const box = createMockControlPlane(Date.now(), me.isAdmin ? {} : { as: 'live' });
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <AsAdmin me={me}>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
}

test('a live-only user never sees the users section', async () => {
  renderSettings(LIVE_ONLY);
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).queryByRole('link', { name: 'Users & Access' })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Add user' })).not.toBeInTheDocument();
  expect(screen.queryByRole('table', { name: 'Users' })).not.toBeInTheDocument();
});

test('the section itself draws nothing, and asks for nothing, for anyone but an administrator', async () => {
  const box = createMockControlPlane(Date.now(), { as: 'live' });
  const requests: string[] = [];
  render(
    <ApiContext
      value={createApiClient({
        fetch: (input, init) => {
          requests.push(`${init?.method ?? 'GET'} ${input}`);
          return box.fetch(input, init);
        },
      })}
    >
      <AsAdmin me={LIVE_ONLY}>
        <UsersSection />
      </AsAdmin>
    </ApiContext>,
  );
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Add user' })).not.toBeInTheDocument();
  });
  expect(requests).toEqual([]);
});

test.each([
  ['invite', 'Users & Access › Invite'],
  ['live only', 'Users & Access › Live only'],
  ['permissions', 'Users & Access › Permissions'],
])('the settings search finds "%s" on the users page', async (text, result) => {
  window.location.hash = `#/settings?q=${encodeURIComponent(text)}`;
  renderSettings(ADMIN_ME);
  const list = await screen.findByRole('list', { name: 'Other settings found' });
  expect(within(list).getByRole('link', { name: new RegExp(result) })).toHaveAttribute(
    'href',
    '#/settings/users',
  );
});

test('the settings search does not lead a live-only user to the users page', async () => {
  window.location.hash = '#/settings?q=invite';
  renderSettings(LIVE_ONLY);
  await screen.findByRole('searchbox', { name: 'Search settings' });
  await waitFor(() => {
    expect(screen.getByText(/No settings match/)).toBeInTheDocument();
  });
  expect(screen.queryByRole('list', { name: 'Other settings found' })).not.toBeInTheDocument();
});

test('a custom level with no permission is refused with its reason', async () => {
  const { requests } = renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  await user.click(box(within(form).getByRole('group', { name: 'Permissions' }), 'Live'));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await within(form).findByText('Choose at least one permission.')).toBeInTheDocument();
  expect(requests).not.toContain('PATCH api/v1/users/ann');
});

test('the box refuses an empty custom set too', async () => {
  const box = createMockControlPlane(Date.now(), {});
  const client = createApiClient({ fetch: box.fetch });
  await expect(
    client.updateUser('ann', { level: 'custom', permissions: [] }),
  ).rejects.toMatchObject({ status: 422 });
});

test('you cannot reset your own password from your panel, nor delete yourself', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Admin');
  expect(within(form).queryByRole('button', { name: 'Set password' })).not.toBeInTheDocument();
  expect(within(form).queryByRole('button', { name: /Send an invite/ })).not.toBeInTheDocument();
  expect(within(form).queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument();
});

test('searching and clearing the search keeps the open panel and its edits', async () => {
  const user = userEvent.setup();
  renderSettings(ADMIN_ME);
  const table = await screen.findByRole('table', { name: 'Users' });
  await user.click(await within(table).findByRole('button', { name: /^Ann/ }));
  const form = await screen.findByRole('form', { name: 'User Ann' });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');

  const field = screen.getByRole('searchbox', { name: 'Search settings' });
  await user.type(field, 'invite');
  await screen.findByRole('list', { name: 'Other settings found' });
  expect(screen.queryByRole('form', { name: 'User Ann' })).not.toBeInTheDocument();
  expect(screen.queryByRole('complementary', { name: 'Ann' })).not.toBeInTheDocument();

  await user.clear(field);
  const back = await screen.findByRole('form', { name: 'User Ann' });
  expect(within(back).getByRole('textbox', { name: 'Name' })).toHaveValue('Ann Lee');
});

test('leaving the settings with an unsaved user panel asks first', async () => {
  const user = userEvent.setup();
  renderSettings(ADMIN_ME);
  const table = await screen.findByRole('table', { name: 'Users' });
  await user.click(await within(table).findByRole('button', { name: /^Ann/ }));
  const form = await screen.findByRole('form', { name: 'User Ann' });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');

  act(() => {
    window.location.hash = '#/live';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });

  const ask = await screen.findByRole('dialog', { name: 'Discard unsaved changes?' });
  expect(within(ask).getByText(/open user panel are lost/)).toBeInTheDocument();
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  expect(screen.getByRole('form', { name: 'User Ann' })).toBeInTheDocument();
});

/*
 * An administrator's access tokens go with them: for good when they are deleted or are no administrator any more, and for as long as
 * they are disabled. Nobody ends five programs without being told.
 */

const TEAM: MockOptions = { accessTokens: 'team' };
const NAMED = 'Door panel, Hall display, Night report and 2 more';

test('deleting an administrator says which access tokens end with them', async () => {
  renderUsers(undefined, TEAM);
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Cleo?' });
  await waitFor(() => {
    expect(ask).toHaveTextContent(
      `5 access tokens they made are revoked for good: ${NAMED}. The programs using them are cut off.`,
    );
  });
});

test('disabling one says which stop until they are enabled again', async () => {
  renderUsers(undefined, TEAM);
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  const ask = await screen.findByRole('dialog', { name: 'Disable' });
  await waitFor(() => {
    expect(ask).toHaveTextContent(
      `Cleo cannot sign in until you enable them again. 5 access tokens they made stop working until then: ${NAMED}.`,
    );
  });
  // What is not saved yet stays, so there is nothing to warn of.
  expect(ask).not.toHaveTextContent('dropped');
});

test("lowering an administrator's level asks first, naming the tokens it ends", async () => {
  const { requests } = renderUsers(undefined, TEAM);
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const ask = await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  expect(ask).toHaveTextContent(`5 access tokens they made are revoked for good: ${NAMED}.`);
  expect(requests.some((one) => one.startsWith('PATCH'))).toBe(false);

  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  expect(requests.some((one) => one.startsWith('PATCH'))).toBe(false);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(
    within(
      await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' }),
    ).getByRole('button', { name: 'Save' }),
  );
  await waitFor(() => {
    expect(requests).toContain('PATCH api/v1/users/cleo');
  });
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

test('another change to an administrator asks nothing', async () => {
  const { requests } = renderUsers(undefined, TEAM);
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.type(
    within(form).getByRole('textbox', { name: 'E-mail (optional)' }),
    'cleo@example.com',
  );
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(requests).toContain('PATCH api/v1/users/cleo');
  });
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('with no token of theirs nothing is said of tokens, and lowering the level asks all the same', async () => {
  const { requests } = renderUsers(async (method, url, answer) => {
    if (method !== 'GET' || !url.endsWith('/access-tokens')) return answer;
    const { items } = (await answer.json()) as { items: AccessToken[] };
    return Response.json({ items: items.filter((token) => token.createdById !== 'cleo') });
  }, TEAM);
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await waitFor(() => {
    expect(requests).toContain('GET api/v1/access-tokens');
  });
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Cleo?' });
  expect(ask).not.toHaveTextContent('token');
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const lower = await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  expect(lower).toHaveTextContent(
    'Cleo is signed out and can no longer manage users or the settings of the server.',
  );
  expect(lower).not.toHaveTextContent('token');
  expect(requests.some((one) => one.startsWith('PATCH'))).toBe(false);
  await user.click(within(lower).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(requests).toContain('PATCH api/v1/users/cleo');
  });
});

test('when the tokens cannot be read it says that there may be some, and lowering the level still asks', async () => {
  const { requests } = renderUsers(
    (method, url, answer) =>
      method === 'GET' && url.endsWith('/access-tokens')
        ? Promise.reject(new TypeError('down'))
        : Promise.resolve(answer),
    TEAM,
  );
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Cleo?' });
  expect(ask).toHaveTextContent('Any access tokens they made are revoked for good.');
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  expect(requests.some((one) => one.startsWith('PATCH'))).toBe(false);
});

test('one who is no administrator has made no token, and the server is not asked', async () => {
  const { requests } = renderUsers(undefined, TEAM);
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Delete' }));
  expect(await screen.findByRole('dialog', { name: 'Delete Ann?' })).not.toHaveTextContent('token');
  expect(requests).not.toContain('GET api/v1/access-tokens');
});

/*
 * An answer may come after its panel was left. It then belongs to nobody's panel: the one that is open now, and what was chosen in it,
 * stay as they are, and a refusal is said on the page.
 */

const REFUSED = () =>
  Response.json(
    { type: 'about:blank', title: 'The server is busy', detail: 'Try again.', status: 503 },
    { status: 503 },
  );

/** Ben's panel, opened with a choice that is not saved. */
async function openBenAndChoose(user: ReturnType<typeof userEvent.setup>) {
  const ben = await openRow(user, 'Ben');
  await user.click(within(ben).getByRole('radio', { name: 'View only' }));
  return ben;
}

function expectBenKept(ben: HTMLElement) {
  expect(screen.getByRole('form', { name: 'User Ben' })).toBe(ben);
  expect(within(ben).getByRole('radio', { name: 'View only' })).toBeChecked();
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
}

const statusCell = (name: string) => {
  const row = within(screen.getByRole('table', { name: 'Users' }))
    .getByRole('button', { name: new RegExp(`^${name}`) })
    .closest('tr');
  return within(row as HTMLElement);
};

test("an answer for one user never closes another's panel, nor drops what was chosen there", async () => {
  let held = Promise.resolve();
  renderUsers(async (method, _url, sent) => {
    if (method === 'PATCH') await held;
    return sent;
  });
  const user = userEvent.setup();
  const ann = await openRow(user, 'Ann');
  await user.click(within(ann).getByRole('button', { name: 'Disable' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Disable' })).getByRole('button', {
      name: 'Disable',
    }),
  );
  await waitFor(() => {
    expect(ann).not.toBeInTheDocument();
  });

  let answer = () => {};
  held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  await user.click(within(await openRow(user, 'Ann')).getByRole('button', { name: 'Enable' }));
  const ben = await openBenAndChoose(user);
  answer();
  await waitFor(() => {
    expect(statusCell('Ann').getByText('Active')).toBeInTheDocument();
  });
  expectBenKept(ben);
  // What was chosen is still known as unsaved: another row asks first.
  await user.click(
    within(screen.getByRole('table', { name: 'Users' })).getByRole('button', { name: /^Ann/ }),
  );
  expect(
    await screen.findByRole('dialog', { name: 'Discard unsaved changes?' }),
  ).toBeInTheDocument();
});

test("a user deleted late takes nobody else's panel along", async () => {
  const { intercept, answer } = holding('DELETE');
  renderUsers(intercept);
  const user = userEvent.setup();
  const ann = await openRow(user, 'Ann');
  await user.click(within(ann).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Ann?' });
  await user.click(within(ask).getByRole('button', { name: 'Delete' }));
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  const ben = await openBenAndChoose(user);
  answer();
  await waitFor(() => {
    expect(
      within(screen.getByRole('table', { name: 'Users' })).queryByRole('button', { name: /^Ann/ }),
    ).not.toBeInTheDocument();
  });
  expectBenKept(ben);
});

test('the answer to a panel that was closed leaves the same user, opened again, alone', async () => {
  const { intercept, answer } = holding('PATCH');
  renderUsers(intercept);
  const user = userEvent.setup();
  const first = await openRow(user, 'Ann');
  await user.click(within(first).getByRole('button', { name: 'Disable' }));
  const ask = await screen.findByRole('dialog', { name: 'Disable' });
  await user.click(within(ask).getByRole('button', { name: 'Disable' }));
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  await user.click(screen.getByRole('button', { name: 'Close' }));
  const again = await openRow(user, 'Ann');
  await user.click(within(again).getByRole('radio', { name: 'Live only' }));
  answer();
  await waitFor(() => {
    expect(statusCell('Ann').getByText('Disabled')).toBeInTheDocument();
  });
  expect(screen.getByRole('form', { name: 'User Ann' })).toBe(again);
  expect(within(again).getByRole('radio', { name: 'Live only' })).toBeChecked();
});

test('a refusal for a user whose panel is gone is said on the page, by name', async () => {
  let refuse = () => {};
  const held = new Promise<void>((resolve) => {
    refuse = resolve;
  });
  renderUsers(async (method, _url, sent) => {
    if (method !== 'PATCH') return sent;
    await held;
    return REFUSED();
  });
  const user = userEvent.setup();
  const ann = await openRow(user, 'Ann');
  await user.click(within(ann).getByRole('button', { name: 'Disable' }));
  const ask = await screen.findByRole('dialog', { name: 'Disable' });
  await user.click(within(ask).getByRole('button', { name: 'Disable' }));
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  const ben = await openBenAndChoose(user);
  const name = within(ben).getByRole('textbox', { name: 'Name' });
  await user.click(name);
  refuse();

  expect(
    await screen.findByText('Ann was not changed. The server is busy. Try again.'),
  ).toBeInTheDocument();
  expectBenKept(ben);
  // Whoever is typing goes on typing.
  expect(name).toHaveFocus();
});

/*
 * Two administrators at once: Save sends what was changed in this panel, and nothing of what it only showed.
 */

/** The list with what each change sent, and another administrator's own client on the same server. */
function renderShared(box = createMockControlPlane(Date.now(), TEAM)) {
  const sent: Record<string, unknown>[] = [];
  const fetch: Fetch = (input, init) => {
    if (init?.method === 'PATCH') {
      sent.push(JSON.parse(init.body as string) as Record<string, unknown>);
    }
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <UsersSection />
    </ApiContext>,
  );
  return { sent, other: createApiClient({ fetch: box.fetch }) };
}

const savedUser = async (api: ReturnType<typeof createApiClient>, id: string) =>
  (await api.listUsers()).find((one) => one.id === id);

test('saving a name does not raise somebody another administrator has lowered meanwhile', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  await other.updateUser('cleo', {
    level: 'viewOnly',
    viewScope: { kind: 'noneExcept', cameras: ['gate'] },
  });

  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([{ name: 'Cleo Lee' }]);
  expect(await savedUser(other, 'cleo')).toMatchObject({
    name: 'Cleo Lee',
    level: 'viewOnly',
    viewScope: { kind: 'noneExcept', cameras: ['gate'] },
  });
});

test('after an answer that knew better, the panel shows it and keeps what was typed', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  await other.updateUser('cleo', { level: 'viewOnly' });
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Disable' })).getByRole('button', {
      name: 'Disable',
    }),
  );
  await waitFor(() => {
    expect(within(form).getByRole('radio', { name: 'View only' })).toBeChecked();
  });
  expect(within(form).getByRole('textbox', { name: 'Name' })).toHaveValue('Cleo Lee');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([{ disabled: true }, { name: 'Cleo Lee' }]);
  expect(await savedUser(other, 'cleo')).toMatchObject({ level: 'viewOnly', status: 'disabled' });
});

test('an administrator who is lowered gets the cameras the panel shows, as the server asks for them', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(
    within(
      await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' }),
    ).getByRole('button', { name: 'Save' }),
  );
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent[0]).toMatchObject({
    level: 'liveOnly',
    viewScope: { kind: 'allExcept', cameras: [] },
  });
  expect(sent[0]).not.toHaveProperty('name');
  expect(sent[0]).not.toHaveProperty('email');
});

test('changing the level of one who is no administrator leaves their cameras out', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent[0]).toMatchObject({ level: 'liveOnly' });
  expect(sent[0]).not.toHaveProperty('viewScope');
});

test('a level picked and picked back is no change, and is not sent', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(within(form).getByRole('radio', { name: 'Full' }));
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  await other.updateUser('cleo', { level: 'viewOnly' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([{ name: 'Cleo Lee' }]);
  expect(await savedUser(other, 'cleo')).toMatchObject({ level: 'viewOnly' });
});

/** Cleo lowered to View only and Save pressed: the question about it, its button pressed. */
async function takeRights(user: ReturnType<typeof userEvent.setup>) {
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const ask = await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  await user.click(within(ask).getByRole('button', { name: 'Save' }));
  return { form, ask };
}

test('taking administrator rights waits for the server with the question open', async () => {
  const { intercept, answer } = holding('PATCH');
  renderUsers(intercept, TEAM);
  const { form, ask } = await takeRights(userEvent.setup());
  expect(ask).toBeInTheDocument();
  expect(within(ask).getByRole('button', { name: 'Save' })).toHaveAttribute('aria-busy', 'true');
  answer();
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(form).not.toBeInTheDocument();
  expect(statusCell('Cleo').getByText('View only')).toBeInTheDocument();
});

test('rights the server will not take stay, and the panel says why with the choice kept', async () => {
  renderUsers((method, _url, sent) => Promise.resolve(method === 'PATCH' ? REFUSED() : sent), TEAM);
  const { form, ask } = await takeRights(userEvent.setup());
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(within(form).getByRole('alert')).toHaveTextContent('The server is busy. Try again.');
  expect(within(form).getByRole('radio', { name: 'View only' })).toBeChecked();
  expect(statusCell('Cleo').getByText('Full')).toBeInTheDocument();
});

test('the focus goes to the link that took the place of the one that was pressed', async () => {
  renderUsers();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Disable' })).getByRole('button', {
      name: 'Disable',
    }),
  );
  await waitFor(() => {
    expect(within(form).getByRole('button', { name: 'Enable' })).toHaveFocus();
  });
  await user.click(within(form).getByRole('button', { name: 'Enable' }));
  await waitFor(() => {
    expect(within(form).getByRole('button', { name: 'Disable' })).toHaveFocus();
  });
});

test('a user deleted late, with their panel open again, leaves nothing unsaved behind', async () => {
  const { intercept, answer } = holding('DELETE');
  renderUsers(intercept);
  const user = userEvent.setup();
  const first = await openRow(user, 'Ann');
  await user.click(within(first).getByRole('button', { name: 'Delete' }));
  const ask = await screen.findByRole('dialog', { name: 'Delete Ann?' });
  await user.click(within(ask).getByRole('button', { name: 'Delete' }));
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  await user.click(screen.getByRole('button', { name: 'Close' }));
  const again = await openRow(user, 'Ann');
  await user.click(within(again).getByRole('radio', { name: 'Live only' }));
  answer();
  await waitFor(() => {
    expect(again).not.toBeInTheDocument();
  });
  expect(await openRow(user, 'Ben')).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a level picked and picked back keeps the access to features that was chosen before', async () => {
  const box = createMockControlPlane(Date.now(), TEAM);
  await createApiClient({ fetch: box.fetch }).updateUser('ann', { features: { cases: 'manage' } });
  const { sent } = renderShared(box);
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const cases = await within(form).findByRole('radiogroup', { name: 'Cases' });
  expect(within(cases).getByRole('radio', { name: 'Manage' })).toBeChecked();
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  expect(
    within(within(form).getByRole('radiogroup', { name: 'Cases' })).getByRole('radio', {
      name: 'Manage',
    }),
  ).toBeChecked();
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([{ name: 'Ann Lee' }]);
});

/*
 * Rights are saved over the ones the panel was built on, or not at all: another administrator's change is never undone unseen.
 */

const ONLY_GATE = { kind: 'noneExcept' as const, cameras: ['gate'] };
const CHANGED = (name: string) =>
  `Nothing was saved: the rights of ${name} were changed meanwhile, and are shown here as they are now.`;

test('lowering somebody who was lowered meanwhile gives them no camera back', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await other.updateUser('cleo', { level: 'viewOnly', viewScope: ONLY_GATE });
  await user.click(screen.getByRole('button', { name: 'Save' }));

  expect(await within(form).findByText(CHANGED('Cleo'))).toBeInTheDocument();
  expect(sent).toEqual([]);
  // She is no administrator any more, so nobody is asked about taking that from her.
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  // Her rights as they are now; the name that was typed stays.
  expect(within(form).getByRole('radio', { name: 'View only' })).toBeChecked();
  const watch = within(form).getByRole('group', { name: 'Cameras they may watch' });
  expect(within(watch).getByRole('radio', { name: 'Only' })).toBeChecked();
  expect(within(form).getByRole('textbox', { name: 'Name' })).toHaveValue('Cleo Lee');
  expect(statusCell('Cleo').getByText('View only')).toBeInTheDocument();

  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toHaveLength(1);
  expect(sent[0]).toMatchObject({ name: 'Cleo Lee', level: 'liveOnly' });
  expect(await savedUser(other, 'cleo')).toMatchObject({
    level: 'liveOnly',
    viewScope: ONLY_GATE,
  });
});

test('one ticked permission does not undo what another administrator lowered', async () => {
  const box = createMockControlPlane(Date.now(), TEAM);
  const other = createApiClient({ fetch: box.fetch });
  await other.updateUser('ben', {
    level: 'custom',
    permissions: ['live', 'playback', 'playbackDownload', 'talk'],
  });
  const { sent } = renderShared(box);
  const user = userEvent.setup();
  const form = await openRow(user, 'Ben');
  await user.click(
    within(form)
      .getAllByRole('checkbox')
      .find((each) => !(each as HTMLInputElement).checked) as HTMLElement,
  );
  await other.updateUser('ben', { level: 'liveOnly' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await within(form).findByText(CHANGED('Ben'))).toBeInTheDocument();
  expect(sent).toEqual([]);
  expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();
  expect(await savedUser(other, 'ben')).toMatchObject({ level: 'liveOnly' });
  // Nothing of the panel's own is left to save.
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
});

test('a right changed by an answer of this page is not saved over either', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await other.updateUser('ann', { viewScope: ONLY_GATE });
  // The answer to Disable brings the other administrator's change into the list.
  await user.click(within(form).getByRole('button', { name: 'Disable' }));
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Disable' })).getByRole('button', {
      name: 'Disable',
    }),
  );
  await within(form).findByRole('button', { name: 'Enable' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await within(form).findByText(CHANGED('Ann'))).toBeInTheDocument();
  expect(sent).toEqual([{ disabled: true }]);
});

test('rights that change while the question about them is open are not taken over', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const ask = await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  await other.updateUser('cleo', { level: 'liveOnly', viewScope: ONLY_GATE });
  await user.click(within(ask).getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(ask).not.toBeInTheDocument();
  });
  expect(within(form).getByText(CHANGED('Cleo'))).toBeInTheDocument();
  expect(sent).toEqual([]);
  expect(await savedUser(other, 'cleo')).toMatchObject({
    level: 'liveOnly',
    viewScope: ONLY_GATE,
  });
});

test('somebody made an administrator meanwhile is not lowered without the question', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await other.updateUser('ann', { level: 'full' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await within(form).findByText(CHANGED('Ann'))).toBeInTheDocument();
  expect(sent).toEqual([]);

  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(
    await screen.findByRole('dialog', { name: 'Take administrator rights from Ann?' }),
  ).toBeInTheDocument();
  expect(sent).toEqual([]);
});

/** The list, its reads answered by `answer` once `from` is called. */
function renderReads(answer: (sent: Response) => Promise<Response>) {
  let on = false;
  const { requests } = renderUsers(
    (method, url, sent) =>
      on && method === 'GET' && url.endsWith('/users') ? answer(sent) : Promise.resolve(sent),
    TEAM,
  );
  return {
    patches: () => requests.filter((one) => one.startsWith('PATCH')),
    from: () => {
      on = true;
    },
  };
}

test('where the rights cannot be read again nothing is saved, and the panel says why', async () => {
  const { patches, from } = renderReads(() => Promise.resolve(REFUSED()));
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  from();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await within(form).findByText('The server is busy. Try again.')).toBeInTheDocument();
  expect(patches()).toEqual([]);
  expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();
});

test('changes discarded while the rights are read again are not saved after all', async () => {
  let answer = () => {};
  const held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  const { patches, from } = renderReads(async (sent) => {
    await held;
    return sent;
  });
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  from();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await user.click(screen.getByRole('button', { name: 'Close' }));
  await user.click(await screen.findByRole('button', { name: 'Discard changes' }));
  answer();
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(patches()).toEqual([]);
});

test('the question cancelled while the rights are read again takes nothing', async () => {
  let held = Promise.resolve();
  const { patches, from } = renderReads(async (sent) => {
    await held;
    return sent;
  });
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const ask = await screen.findByRole('dialog', { name: 'Take administrator rights from Cleo?' });
  let answer = () => {};
  held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  from();
  await user.click(within(ask).getByRole('button', { name: 'Save' }));
  await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
  answer();
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Save' })).not.toHaveAttribute('aria-busy');
  });
  expect(patches()).toEqual([]);
  expect(form).toBeInTheDocument();
});

test('what was typed or picked back to what it was is no change, and is not sent', async () => {
  const { sent, other } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  const mail = within(form).getByRole('textbox', { name: 'E-mail (optional)' });
  await user.type(mail, 'x');
  await user.clear(mail);
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  await other.updateUser('cleo', { email: 'cleo@example.com' });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([{ name: 'Cleo Lee' }]);
  expect(await savedUser(other, 'cleo')).toMatchObject({ email: 'cleo@example.com' });
});

test('cameras, permissions and features put back to what they were are no change either', async () => {
  const box = createMockControlPlane(Date.now(), TEAM);
  await createApiClient({ fetch: box.fetch }).updateUser('ben', {
    level: 'custom',
    permissions: ['live', 'playback'],
    viewScope: { kind: 'allExcept', cameras: [] },
  });
  renderShared(box);
  const user = userEvent.setup();
  const form = await openRow(user, 'Ben');
  const save = screen.getByRole('button', { name: 'Save' });
  const talk = within(form)
    .getAllByRole('checkbox')
    .find((each) => !(each as HTMLInputElement).checked) as HTMLElement;
  await user.click(talk);
  expect(save).toBeEnabled();
  await user.click(talk);
  expect(save).toBeDisabled();

  const cases = await within(form).findByRole('radiogroup', { name: 'Cases' });
  const was = within(cases).getByRole('radio', { checked: true });
  await user.click(
    within(cases)
      .getAllByRole('radio')
      .find((each) => each !== was) as HTMLElement,
  );
  expect(save).toBeEnabled();
  await user.click(was);
  expect(save).toBeDisabled();

  const watch = within(form).getByRole('radiogroup', {
    name: 'Cameras they may watch: which cameras',
  });
  await user.click(within(watch).getByRole('radio', { name: 'Only' }));
  expect(save).toBeEnabled();
  await user.click(within(watch).getByRole('radio', { name: 'All' }));
  expect(save).toBeDisabled();
});

test('Enter with nothing changed sends nothing and leaves the panel as it is', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  fireEvent.submit(form);
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(sent).toEqual([]);
  expect(form).toBeInTheDocument();

  // Nor after a level that was picked back: there is nothing to save, nor to ask about on leaving.
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  expect(screen.getByRole('button', { name: 'Save' })).toBeEnabled();
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  fireEvent.submit(form);
  await new Promise((resolve) => setTimeout(resolve, 50));
  expect(sent).toEqual([]);
  await user.click(
    within(screen.getByRole('table', { name: 'Users' })).getByRole('button', { name: /^Ben/ }),
  );
  expect(await screen.findByRole('form', { name: 'User Ben' })).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('a space after the name is nothing to send: Save closes the panel', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' ');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([]);
});

test('a password refused after its dialog was closed is said above the list, by name', async () => {
  let refuse = () => {};
  const held = new Promise<void>((resolve) => {
    refuse = resolve;
  });
  renderUsers(async (method, _url, sent) => {
    if (method !== 'PUT') return sent;
    await held;
    return REFUSED();
  });
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('button', { name: 'Set password' }));
  const dialog = await screen.findByRole('dialog', { name: 'Set a password for Ann' });
  await user.type(within(dialog).getByLabelText('New password'), 'made-up-for-this-test');
  await user.click(within(dialog).getByRole('button', { name: 'Set password' }));
  await user.keyboard('{Escape}');
  expect(dialog).not.toBeInTheDocument();
  refuse();
  const said = await screen.findByText(
    'The password of Ann was not set. The server is busy. Try again.',
  );
  expect(said).toHaveAttribute('role', 'alert');
  expect(form).not.toContainElement(said);
});

test('a choice of cameras that was dropped is not shown as chosen any more', async () => {
  const { sent, other } = renderShared();
  await other.updateUser('ann', { viewScope: { kind: 'allExcept', cameras: [] } });
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const watch = () => within(within(form).getByRole('group', { name: 'Cameras they may watch' }));
  expect(watch().getByRole('radio', { name: 'All' })).toBeChecked();
  await user.click(watch().getByRole('radio', { name: 'Only' }));
  expect(form).toHaveTextContent('No camera is chosen, so they will see nothing.');
  // Neither the level nor the cameras changed: only what she may do with cases.
  await other.updateUser('ann', { features: { cases: 'manage' } });
  await user.click(screen.getByRole('button', { name: 'Save' }));
  expect(await within(form).findByText(CHANGED('Ann'))).toBeInTheDocument();
  expect(sent).toEqual([]);
  expect(watch().getByRole('radio', { name: 'All' })).toBeChecked();
  expect(form).not.toHaveTextContent('No camera is chosen');
});

/*
 * Save takes a moment, and the panel can be used meanwhile: what is changed then is not in what was
 * sent, so the panel never closes over it.
 */

test.each([
  ['a name', 'Name', ' Lee', 'Ann Lee'],
  ['an address', 'E-mail (optional)', '.test', 'ann@example.com.test'],
])(
  '%s typed while the rights are read again ends that save, and the next one sends it',
  async (_what, field, typed, whole) => {
    let held = Promise.resolve();
    const { patches, from } = renderReads(async (sent) => {
      await held;
      return sent;
    });
    const user = userEvent.setup();
    const form = await openRow(user, 'Ann');
    await user.click(within(form).getByRole('radio', { name: 'Live only' }));
    let answer = () => {};
    held = new Promise<void>((resolve) => {
      answer = resolve;
    });
    from();
    const save = screen.getByRole('button', { name: 'Save' });
    await user.click(save);
    await user.type(within(form).getByRole('textbox', { name: field }), typed);
    answer();
    await waitFor(() => {
      expect(save).not.toHaveAttribute('aria-busy');
    });
    expect(patches()).toEqual([]);
    expect(screen.getByRole('form', { name: 'User Ann' })).toBe(form);
    expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();
    expect(within(form).getByRole('textbox', { name: field })).toHaveValue(whole);

    await user.click(save);
    await waitFor(() => {
      expect(form).not.toBeInTheDocument();
    });
    expect(patches()).toHaveLength(1);
  },
);

test('a right picked while the rights are read again ends that save too', async () => {
  let answer = () => {};
  const held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  const { patches, from } = renderReads(async (sent) => {
    await held;
    return sent;
  });
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  from();
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(save);
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  answer();
  await waitFor(() => {
    expect(save).not.toHaveAttribute('aria-busy');
  });
  expect(patches()).toEqual([]);
  expect(within(form).getByRole('radio', { name: 'Custom' })).toBeChecked();
  expect(save).toBeEnabled();
});

test('a choice made while the change is on its way stays in the panel, and the next Save sends it alone', async () => {
  const box = createMockControlPlane(Date.now(), TEAM);
  const sent: unknown[] = [];
  let held = Promise.resolve();
  const fetch: Fetch = async (input, init) => {
    const answer = await box.fetch(input, init);
    if (init?.method === 'PATCH') {
      sent.push(JSON.parse(init.body as string));
      await held;
    }
    return answer;
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <UsersSection />
    </ApiContext>,
  );
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  let answer = () => {};
  held = new Promise<void>((resolve) => {
    answer = resolve;
  });
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(save);
  await waitFor(() => {
    expect(sent).toHaveLength(1);
  });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), ' Lee');
  const watch = within(form).getByRole('radiogroup', {
    name: 'Cameras they may watch: which cameras',
  });
  await user.click(within(watch).getByRole('radio', { name: 'Only' }));
  answer();
  await waitFor(() => {
    expect(save).not.toHaveAttribute('aria-busy');
  });
  expect(screen.getByRole('form', { name: 'User Ann' })).toBe(form);
  expect(within(form).getByRole('textbox', { name: 'Name' })).toHaveValue('Ann Lee');
  expect(within(form).getByRole('radio', { name: 'Live only' })).toBeChecked();
  expect(within(watch).getByRole('radio', { name: 'Only' })).toBeChecked();

  // Their rights are as this panel made them: no one else's change, so nothing is dropped.
  await user.click(save);
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([
    { level: 'liveOnly', features: expect.anything() as unknown },
    { name: 'Ann Lee', viewScope: { kind: 'noneExcept', cameras: [] } },
  ]);
});

test('what is changed while a user is being added goes on in the panel of the user just made', async () => {
  const { intercept, answer } = holding('POST');
  const { requests } = renderUsers(intercept, TEAM);
  const user = userEvent.setup();
  await user.click(await screen.findByRole('button', { name: 'Add user' }));
  const form = await screen.findByRole('form', { name: 'New user' });
  await user.type(within(form).getByRole('textbox', { name: 'Name' }), 'Dana');
  await user.click(screen.getByRole('button', { name: 'Add and invite' }));
  await user.click(within(form).getByRole('radio', { name: 'Live only' }));
  answer();

  const made = await screen.findByRole('form', { name: 'User Dana' });
  expect(within(made).getByRole('radio', { name: 'Live only' })).toBeChecked();
  await user.click(
    within(await screen.findByRole('dialog', { name: 'Invite link' })).getByRole('button', {
      name: 'Done',
    }),
  );
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(made).not.toBeInTheDocument();
  });
  expect(requests.filter((one) => /^POST .*\/users$/.test(one))).toHaveLength(1);
  expect(requests.filter((one) => one.startsWith('PATCH'))).toHaveLength(1);
  expect(statusCell('Dana').getByText('Live only')).toBeInTheDocument();
});

test('an administrator picked lower and back has no cameras to save, whatever was chosen between', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Cleo');
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  const watch = within(form).getByRole('radiogroup', {
    name: 'Cameras they may watch: which cameras',
  });
  await user.click(within(watch).getByRole('radio', { name: 'Only' }));
  expect(save).toBeEnabled();

  await user.click(within(form).getByRole('radio', { name: 'Full' }));
  expect(save).toBeDisabled();
  await user.click(screen.getByRole('button', { name: 'Close' }));
  expect(form).not.toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(sent).toEqual([]);
});

test('cameras somebody might change are no change once they may change none again', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const save = screen.getByRole('button', { name: 'Save' });
  await user.click(within(form).getByRole('radio', { name: 'Custom' }));
  await user.click(box(form, 'Edit device settings'));
  const change = within(form).getByRole('radiogroup', {
    name: 'Cameras they may change: which cameras',
  });
  await user.click(within(change).getByRole('radio', { name: 'All' }));
  expect(save).toBeEnabled();

  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  expect(save).toBeDisabled();
  expect(sent).toEqual([]);
});

test('the cameras chosen for one who is no administrator are still there after a look at Full', async () => {
  const { sent } = renderShared();
  const user = userEvent.setup();
  const form = await openRow(user, 'Ann');
  const watch = () =>
    within(form).getByRole('radiogroup', { name: 'Cameras they may watch: which cameras' });
  await user.click(within(watch()).getByRole('radio', { name: 'Only' }));
  await user.click(within(form).getByRole('radio', { name: 'Full' }));
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  expect(within(watch()).getByRole('radio', { name: 'Only' })).toBeChecked();
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(form).not.toBeInTheDocument();
  });
  expect(sent).toEqual([{ viewScope: { kind: 'noneExcept', cameras: [] } }]);
});
