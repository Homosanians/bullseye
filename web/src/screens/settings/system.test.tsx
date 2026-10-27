import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { applyThemeChoice } from '../../theme';
import { Settings } from '../Settings';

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

beforeEach(() => {
  window.location.hash = '#/settings/system';
});

afterEach(() => {
  applyThemeChoice('system');
});

function renderSystem() {
  const box = createMockControlPlane(Date.now());
  const patches: string[] = [];
  const fetch: Fetch = (input, init) => {
    if (init?.method === 'PATCH' && typeof init.body === 'string') patches.push(init.body);
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <Routed />
    </ApiContext>,
  );
  return { patches };
}

const systemForm = () => screen.findByRole('form', { name: 'System' });

function tipOf(form: HTMLElement, label: string) {
  const row = Array.from(form.querySelectorAll<HTMLElement>('[data-setting-row]')).find(
    (candidate) => candidate.querySelector('[id$="-label"]')?.textContent === label,
  );
  if (!row) throw new Error(`no row ${label}`);
  return row.querySelector('[role="tooltip"]')?.textContent ?? null;
}

test('the system page shows how long the event and audit logs keep their entries', async () => {
  renderSystem();
  const form = await systemForm();
  const events = within(form).getByRole('spinbutton', { name: 'Keep events for' });
  const audit = within(form).getByRole('spinbutton', { name: 'Keep the audit log for' });
  expect(events).toHaveValue(90);
  expect(audit).toHaveValue(365);
  expect(events).toHaveAttribute('min', '7');
  expect(events).toHaveAttribute('max', '3650');
  expect(audit).toHaveAttribute('min', '30');
  expect(audit).toHaveAttribute('max', '3650');
  expect(tipOf(form, 'Keep events for')).toContain('deleted from the event log');
  expect(tipOf(form, 'Keep the audit log for')).toContain('deleted from the audit log');
  // Global only: no camera choice on the page.
  expect(within(form).queryByText(/this camera/i)).not.toBeInTheDocument();
});

test('a changed log retention is saved, refused below the server’s minimum, and reset to the default', async () => {
  const user = userEvent.setup();
  const { patches } = renderSystem();
  const form = await systemForm();
  const events = within(form).getByRole('spinbutton', { name: 'Keep events for' });

  await user.clear(events);
  await user.type(events, '6');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(events).toBeInvalid();
  });

  await user.clear(events);
  await user.type(events, '30');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });
  expect(patches.at(-1)).toContain('"logs.event_days":30');
  expect(events).toHaveValue(30);

  await user.click(within(form).getByRole('button', { name: /^Reset Keep events for to default/ }));
  expect(events).toHaveValue(90);
  await user.click(screen.getByRole('button', { name: 'Save' }));
  await waitFor(() => {
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });
  expect(
    within(form).queryByRole('button', { name: /^Reset Keep events for to default/ }),
  ).not.toBeInTheDocument();
});
