import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { MOCK_ONVIF_PASSWORD, MOCK_ONVIF_USERNAME, createMockFetch } from '../api/mock';
import { App } from '../App';
import { formatLastEvent } from './format';

const NOW = Date.parse('2026-10-12T12:00:00Z');

function renderApp() {
  return render(
    <ApiContext value={createApiClient({ fetch: createMockFetch() })}>
      <App />
    </ApiContext>,
  );
}

beforeEach(() => {
  window.location.hash = '';
});

test('formats the last event relative to now, then as a date', () => {
  expect(formatLastEvent(null, NOW)).toBe('None');
  expect(formatLastEvent('2026-10-12T11:59:40Z', NOW)).toBe('Just now');
  expect(formatLastEvent('2026-10-12T11:59:00Z', NOW)).toBe('1 minute ago');
  expect(formatLastEvent('2026-10-12T11:29:00Z', NOW)).toBe('31 minutes ago');
  expect(formatLastEvent('2026-10-12T09:00:00Z', NOW)).toBe('3 hours ago');
  expect(formatLastEvent('2026-10-09T09:00:00Z', NOW)).toMatch(/^Oct 9, 2026/);
});

test('the shell opens on Devices and lists the cameras', async () => {
  renderApp();

  expect(screen.getByRole('link', { name: 'Devices' })).toHaveAttribute('aria-current', 'page');
  expect(screen.getByRole('status')).toHaveTextContent('Loading devices');

  const table = await screen.findByRole('table', { name: 'Devices' });
  expect(within(table).getAllByRole('row')).toHaveLength(11);
  expect(within(table).getByRole('button', { name: 'Gate' })).toBeInTheDocument();
});

test('an area without a screen shows a placeholder', async () => {
  window.location.hash = '#/rules';
  renderApp();

  expect(await screen.findByRole('region', { name: 'Rules' })).toHaveTextContent('not built yet');
  expect(screen.getByRole('link', { name: 'Rules' })).toHaveAttribute('aria-current', 'page');
  expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Rules');
});

test('a wrong password keeps the credential card open and names the usual causes', async () => {
  const user = userEvent.setup();
  renderApp();
  await screen.findByRole('table');

  await user.click(screen.getByRole('button', { name: 'Add camera' }));
  await user.click(await screen.findByRole('button', { name: /Barn/ }));

  const dialog = screen.getByRole('dialog', { name: 'New camera found' });
  const proceed = within(dialog).getByRole('button', { name: 'Proceed' });
  expect(proceed).toBeDisabled();

  await user.type(within(dialog).getByLabelText('Username'), MOCK_ONVIF_USERNAME);
  await user.type(within(dialog).getByLabelText('Password'), 'not-the-password');
  await user.click(proceed);

  const alert = await within(dialog).findByRole('alert');
  expect(alert).toHaveTextContent('The camera refused the login');
  expect(within(alert).getAllByRole('listitem')).toHaveLength(3);
  expect(screen.getByRole('dialog', { name: 'New camera found' })).toBeInTheDocument();

  await user.clear(within(dialog).getByLabelText('Password'));
  await user.type(within(dialog).getByLabelText('Password'), `${MOCK_ONVIF_PASSWORD}{Enter}`);

  expect(await screen.findByRole('dialog', { name: 'Assign streams' })).toBeInTheDocument();
  expect(screen.getByLabelText('Main stream')).toHaveValue('profile_1');
  expect(screen.getByLabelText('Sub stream')).toHaveValue('profile_2');
});
