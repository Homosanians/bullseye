/*
 * README rule 23: save state lives on the Save button. Save is off with
 * nothing to save, on after an edit, busy until the box answers, then off again (a dialog or a
 * panel closes); a refusal keeps the edit and Save on. Never a status line about saving.
 */
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { parseRoute } from '../navigation';
import { AsAdmin } from '../test/asAdmin';
import { Devices } from './Devices';
import { Settings } from './Settings';
import { MailServerCard } from './settings/MailServerCard';
import { UsersSection } from './settings/UsersSection';

/** Words a status line about saving would use; any found must be read out only. */
const SAVE_WORDS = /^(Saving…|Saved\b.*|\d+ unsaved changes?|Not saved\b.*|No changes)$/;

function expectNoVisibleSaveText() {
  for (const found of screen.queryAllByText(SAVE_WORDS)) {
    expect(found.closest('.sr-only')).not.toBeNull();
  }
}

/** The mock box, with the first request matching `held` kept until `release()`. */
function holding(held: (method: string, url: string) => boolean) {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  let release: () => void = () => undefined;
  let caught = false;
  const fetch: Fetch = (input, init) => {
    const method = init?.method ?? 'GET';
    if (!caught && held(method, input)) {
      caught = true;
      return new Promise<void>((resolve) => {
        release = resolve;
      }).then(() => box.fetch(input, init));
    }
    return box.fetch(input, init);
  };
  return {
    box,
    fetch,
    release: () => {
      release();
    },
  };
}

function refusing(method: string, path: string, message: string): Fetch {
  const box = createMockControlPlane(Date.now(), { retentionStrategy: 'days' });
  return (input, init) =>
    (init?.method ?? 'GET') === method && input.includes(path)
      ? Promise.resolve(
          Response.json(
            {
              type: 'urn:bullseye:problem:validation',
              title: 'Not like this',
              status: 422,
              errors: [{ path: 'name', message }],
            },
            { status: 422, headers: { 'Content-Type': 'application/problem+json' } },
          ),
        )
      : box.fetch(input, init);
}

function useHash() {
  return useSyncExternalStore(
    (onChange) => {
      window.addEventListener('hashchange', onChange);
      return () => {
        window.removeEventListener('hashchange', onChange);
      };
    },
    () => window.location.hash,
  );
}

function RoutedSettings() {
  return <Settings path={useHash().replace(/^#\/settings\/?/, '')} />;
}

function RoutedDevices() {
  return <Devices path={parseRoute(useHash()).path} />;
}

const saveButton = (within_: HTMLElement = document.body) =>
  within(within_).getByRole('button', { name: 'Save' });

// ---------- Settings pages: the save bar ----------

test('a settings page: Save off at rest, on after an edit, busy until the box answers, then off', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const held = holding((method, url) => method === 'PATCH' && url.includes('settings'));
  render(
    <ApiContext value={createApiClient({ fetch: held.fetch })}>
      <RoutedSettings />
    </ApiContext>,
  );
  const form = await screen.findByRole('form', { name: 'System' });
  const events = within(form).getByRole('spinbutton', { name: 'Keep events for' });

  expect(saveButton()).toBeDisabled();
  expect(screen.queryByRole('button', { name: 'Discard' })).toBeNull();
  expectNoVisibleSaveText();

  await user.clear(events);
  await user.type(events, '30');
  expect(saveButton()).toBeEnabled();
  expect(screen.getByRole('button', { name: 'Discard' })).toBeInTheDocument();
  // The count is only read out, with Save.
  expect(saveButton()).toHaveAccessibleDescription('1 unsaved change');
  expectNoVisibleSaveText();

  await user.click(saveButton());
  await waitFor(() => {
    expect(saveButton()).toHaveAttribute('aria-busy', 'true');
  });
  expectNoVisibleSaveText();

  held.release();
  await waitFor(() => {
    expect(saveButton()).toBeDisabled();
  });
  expect(saveButton()).not.toHaveAttribute('aria-busy');
  expect(screen.queryByRole('button', { name: 'Discard' })).toBeNull();
  expect(events).toHaveValue(30);
  expectNoVisibleSaveText();
  // No toast that only says it was saved; a screen reader still hears it.
  for (const toasts of document.querySelectorAll('[data-toasts]')) {
    expect(toasts).toBeEmptyDOMElement();
  }
  expect(await screen.findByText('Settings saved')).toHaveClass('sr-only');
});

test('a settings page: a refusal keeps the edit at its field and Save on', async () => {
  window.location.hash = '#/settings/system';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now());
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <RoutedSettings />
    </ApiContext>,
  );
  const form = await screen.findByRole('form', { name: 'System' });
  const events = within(form).getByRole('spinbutton', { name: 'Keep events for' });

  await user.clear(events);
  await user.type(events, '6');
  await user.click(saveButton());

  await waitFor(() => {
    expect(events).toBeInvalid();
  });
  expect(events).toHaveValue(6);
  expect(saveButton()).toBeEnabled();
  expect(saveButton()).not.toHaveAttribute('aria-busy');
  expectNoVisibleSaveText();
});

// ---------- A dialog: Rename camera ----------

beforeEach(() => {
  window.history.replaceState(null, '', '#/devices');
});

async function openRename(user: ReturnType<typeof userEvent.setup>) {
  const table = await screen.findByRole('table', { name: 'Devices' });
  await user.click(within(table).getByRole('button', { name: 'Gate' }));
  const panel = await screen.findByRole('complementary', { name: 'Gate' });
  await user.click(within(panel).getByRole('button', { name: 'Rename' }));
  return screen.getByRole('dialog', { name: 'Rename camera' });
}

test('Rename camera: Save off at rest, on after an edit, busy until the box answers, then the dialog closes', async () => {
  const user = userEvent.setup();
  const held = holding((method, url) => method === 'PATCH' && url.includes('devices'));
  render(
    <ApiContext value={createApiClient({ fetch: held.fetch })}>
      <RoutedDevices />
    </ApiContext>,
  );
  const dialog = await openRename(user);
  const field = within(dialog).getByRole('textbox', { name: 'Name' });

  expect(saveButton(dialog)).toBeDisabled();
  await user.type(field, ' 2');
  expect(saveButton(dialog)).toBeEnabled();

  await user.click(saveButton(dialog));
  expect(saveButton(dialog)).toHaveAttribute('aria-busy', 'true');
  expect(saveButton(dialog)).toHaveTextContent('Save');
  expectNoVisibleSaveText();

  held.release();
  await waitFor(() => {
    expect(screen.queryByRole('dialog', { name: 'Rename camera' })).toBeNull();
  });
});

test('Rename camera: a refusal keeps the name at its field and Save on', async () => {
  const user = userEvent.setup();
  render(
    <ApiContext
      value={createApiClient({
        fetch: refusing('PATCH', 'devices', 'That name is taken by the recorder.'),
      })}
    >
      <RoutedDevices />
    </ApiContext>,
  );
  const dialog = await openRename(user);
  const field = within(dialog).getByRole('textbox', { name: 'Name' });
  await user.type(field, ' 2');
  await user.click(saveButton(dialog));

  await waitFor(() => {
    expect(field).toHaveAttribute('aria-invalid', 'true');
  });
  expect(field).toHaveValue('Gate 2');
  expect(saveButton(dialog)).toBeEnabled();
  expect(saveButton(dialog)).not.toHaveAttribute('aria-busy');
});

// ---------- A card: the mail server ----------

test('the mail card: Save off at rest, on after an edit, busy until the box answers, then off', async () => {
  const user = userEvent.setup();
  const held = holding((method, url) => method === 'PUT' && url.includes('notifications/mail'));
  await createApiClient({ fetch: held.box.fetch }).putMailServer({
    host: 'mail.example.net',
    port: 587,
    security: 'starttls',
    userName: 'box',
    password: 'kept',
    fromAddress: 'box@example.net',
  });
  render(
    <ApiContext value={createApiClient({ fetch: held.fetch })}>
      <AsAdmin>
        <MailServerCard />
      </AsAdmin>
    </ApiContext>,
  );
  const host = await screen.findByLabelText('Mail host');
  await waitFor(() => {
    expect(host).toBeEnabled();
  });
  expect(saveButton()).toBeDisabled();

  await user.clear(host);
  await user.type(host, 'smtp.example.net');
  expect(saveButton()).toBeEnabled();
  await user.click(saveButton());
  expect(saveButton()).toHaveAttribute('aria-busy', 'true');
  expectNoVisibleSaveText();

  held.release();
  await waitFor(() => {
    expect(screen.getByRole('button', { name: /Save/ })).toBeDisabled();
  });
  expect(screen.getByRole('button', { name: /Save/ })).not.toHaveAttribute('aria-busy');
});

// ---------- A panel: a user ----------

async function openUser(user: ReturnType<typeof userEvent.setup>, name: string) {
  const table = await screen.findByRole('table', { name: 'Users' });
  await user.click(await within(table).findByRole('button', { name: new RegExp(`^${name}`) }));
  return screen.findByRole('form', { name: `User ${name}` });
}

test('a user panel: Save off at rest, on after an edit, busy until the box answers, then the panel closes', async () => {
  window.location.hash = '#/settings/users';
  const user = userEvent.setup();
  const held = holding((method, url) => method === 'PATCH' && url.includes('users'));
  render(
    <ApiContext value={createApiClient({ fetch: held.fetch })}>
      <UsersSection />
    </ApiContext>,
  );
  const form = await openUser(user, 'Ben');
  expect(saveButton()).toBeDisabled();

  await user.type(within(form).getByRole('textbox', { name: 'Name' }), 'jamin');
  expect(saveButton()).toBeEnabled();
  await user.click(saveButton());
  expect(saveButton()).toHaveAttribute('aria-busy', 'true');
  expectNoVisibleSaveText();

  held.release();
  await waitFor(() => {
    expect(screen.queryByRole('form', { name: 'User Ben' })).toBeNull();
  });
});

test('a user panel: a refusal keeps the choice and Save on', async () => {
  window.location.hash = '#/settings/users';
  const user = userEvent.setup();
  const box = createMockControlPlane(Date.now(), {});
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <UsersSection />
    </ApiContext>,
  );
  const form = await openUser(user, 'Admin');
  await user.click(within(form).getByRole('radio', { name: 'View only' }));
  await user.click(saveButton());
  const ask = await screen.findByRole('dialog', { name: 'Take administrator rights from Admin?' });
  await user.click(within(ask).getByRole('button', { name: 'Save' }));

  expect(await screen.findByText('There must be at least one active admin.')).toBeInTheDocument();
  expect(within(form).getByRole('radio', { name: 'View only' })).toBeChecked();
  expect(saveButton()).toBeEnabled();
  expect(saveButton()).not.toHaveAttribute('aria-busy');
});
