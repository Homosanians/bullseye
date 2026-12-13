import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, test, vi } from 'vitest';
import { ApiError, type ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { PROBLEM_VALIDATION, type ModeToken, type ModeTokenCreated } from '../../api/types';
import { ModeTokensCard } from './ModeTokensCard';

const SECRET = 'q9Zx3lV0w2Rk7bTn4sYc1uHm8dJf6aPe5gLo-_QiWvE';

const used: ModeToken = {
  id: 't1',
  name: 'Gantry tablet',
  createdBy: 'Usera',
  created: '2026-11-20T10:00:00Z',
  lastUsed: '2026-11-23T18:00:00Z',
};

function setup(
  first: ModeToken[] = [],
  calls: Partial<Pick<ApiClient, 'createModeToken' | 'revokeModeToken'>> = {},
) {
  const created: ModeTokenCreated = {
    token: {
      id: 't2',
      name: 'Door keypad',
      createdBy: 'admin',
      created: '2026-11-24T09:00:00Z',
      lastUsed: null,
    },
    secret: SECRET,
  };
  const api = {
    listModeTokens: vi.fn(() => Promise.resolve(first)),
    createModeToken: vi.fn(() => Promise.resolve(created)),
    revokeModeToken: vi.fn(() => Promise.resolve()),
    ...calls,
  };
  render(
    <ApiContext value={api as unknown as ApiClient}>
      <ModeTokensCard origin="https://bullseye.local" />
    </ApiContext>,
  );
  return api;
}

test('new token shows secret once', async () => {
  const api = setup();
  expect(await screen.findByText('No token yet')).toBeInTheDocument();

  await userEvent.click(screen.getByRole('button', { name: 'New token' }));
  const dialog = screen.getByRole('dialog', { name: 'New token' });
  // No vendor default: the admin names the token, and Create waits for a name.
  expect(within(dialog).getByLabelText('Name')).toHaveValue('');
  expect(within(dialog).getByRole('button', { name: 'Create' })).toBeDisabled();
  await userEvent.type(within(dialog).getByLabelText('Name'), 'Door keypad');
  await userEvent.click(within(dialog).getByRole('button', { name: 'Create' }));

  expect(api.createModeToken).toHaveBeenCalledWith('Door keypad');
  const shown = await screen.findByRole('dialog', { name: 'Token for Door keypad' });
  expect(screen.queryByRole('dialog', { name: 'New token' })).not.toBeInTheDocument();
  expect(within(shown).getByLabelText('Token')).toHaveValue(SECRET);
  expect(within(shown).getByRole('button', { name: 'Copy token' })).toBeInTheDocument();
  expect(
    within(shown).getByText('PUT https://bullseye.local/api/v1/modes/active'),
  ).toBeInTheDocument();
  expect(shown.textContent).not.toContain('·');

  // The table lists the token, never its secret.
  const table = screen.getByRole('table', { name: 'Automation tokens' });
  expect(within(table).getByText('Door keypad')).toBeInTheDocument();
  expect(within(table).getByText('Never')).toBeInTheDocument();

  await userEvent.click(within(shown).getByRole('button', { name: 'Done' }));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(document.body.textContent).not.toContain(SECRET);
});

test('a taken name is said under the field and the dialog stays', async () => {
  const api = setup([], {
    createModeToken: vi.fn(() =>
      Promise.reject(
        new ApiError({
          type: PROBLEM_VALIDATION,
          title: 'Some values are not valid',
          status: 422,
          errors: [
            { path: 'name', message: 'A token with this name exists. Choose another name.' },
          ],
        }),
      ),
    ),
  });
  await userEvent.click(await screen.findByRole('button', { name: 'New token' }));
  const dialog = screen.getByRole('dialog', { name: 'New token' });
  await userEvent.type(within(dialog).getByLabelText('Name'), 'Door keypad');
  await userEvent.click(within(dialog).getByRole('button', { name: 'Create' }));

  expect(api.createModeToken).toHaveBeenCalledTimes(1);
  expect(
    await within(dialog).findByText('A token with this name exists. Choose another name.'),
  ).toBeInTheDocument();
  expect(screen.getByRole('dialog', { name: 'New token' })).toBeInTheDocument();
});

test('Revoke asks first, then removes the row', async () => {
  const api = setup([used]);
  const table = await screen.findByRole('table', { name: 'Automation tokens' });
  expect(within(table).getByText('Gantry tablet')).toBeInTheDocument();
  expect(within(table).getByText(/^Made .* by Usera$/)).toBeInTheDocument();

  await userEvent.click(within(table).getByRole('button', { name: 'Revoke' }));
  const ask = screen.getByRole('dialog', { name: 'Revoke Gantry tablet?' });
  expect(api.revokeModeToken).not.toHaveBeenCalled();
  expect(within(ask).getByRole('button', { name: 'Cancel' })).toHaveFocus();

  await userEvent.click(within(ask).getByRole('button', { name: 'Revoke' }));
  expect(api.revokeModeToken).toHaveBeenCalledWith('t1');
  await waitFor(() => {
    expect(screen.queryByText('Gantry tablet')).not.toBeInTheDocument();
  });
  expect(screen.getByText('No token yet')).toBeInTheDocument();
});
