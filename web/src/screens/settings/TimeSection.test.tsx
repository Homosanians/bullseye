import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import axe from 'axe-core';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxTime } from '../../api/types';
import { AsAdmin } from '../../test/asAdmin';
import { BoxTimeProvider, formatClock, setBoxFormat, useBoxFormat } from '../../time/boxTime';
import { Settings } from '../Settings';

// 15:05 UTC on 13 October 2026.
const AT = Date.UTC(2026, 9, 13, 15, 5);

/** Shows one fixed moment the way the app now writes times. */
function Probe() {
  useBoxFormat();
  return <p data-testid="probe">{formatClock(AT)}</p>;
}

function renderPage(change?: (time: BoxTime) => BoxTime, me?: Parameters<typeof AsAdmin>[0]['me']) {
  const box = createMockControlPlane(Date.now());
  const fetch: Fetch = async (input, init) => {
    const answer = await box.fetch(input, init);
    if (
      !change ||
      (init?.method ?? 'GET') !== 'GET' ||
      input.replace(/^api\/v1\//, '') !== 'time'
    ) {
      return answer;
    }
    return new Response(JSON.stringify(change((await answer.json()) as BoxTime)), {
      headers: { 'Content-Type': 'application/json' },
    });
  };
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin {...(me ? { me } : {})}>
        <BoxTimeProvider>
          <Probe />
          <Settings path="time" />
        </BoxTimeProvider>
      </AsAdmin>
    </ApiContext>,
  );
}

beforeEach(() => {
  window.location.hash = '#/settings/time';
});

afterEach(() => {
  setBoxFormat(null);
});

test('the page shows the zone the formats and the ntp state in words', async () => {
  renderPage();
  const form = await screen.findByRole('form', { name: 'Time' });
  expect(within(form).getByRole('button', { name: /^Time zone UTC/ })).toHaveTextContent(
    /UTC\+0 now/,
  );
  expect(within(form).getByRole('radio', { name: '24-hour' })).toBeChecked();
  expect(within(form).getByRole('radio', { name: 'Day, month, year' })).toBeChecked();
  // The example is the Date format row's own note, under its radios, not a line at the card's edge.
  const today = within(form).getByText(/Today is shown as \d\d\/\d\d\/\d{4}\./);
  expect(today.closest('[data-setting-note]')).toBeNull();
  expect(within(form).getByRole('radiogroup', { name: 'Date format' })).toHaveAttribute(
    'aria-describedby',
    expect.stringContaining(today.closest('[id]')?.id ?? 'none'),
  );
  const ntp = await within(form).findByRole('region', { name: 'NTP status' });
  expect(within(ntp).getByText('ntp.example.com')).toBeInTheDocument();
  expect(within(ntp).getByText('Off by 40 ms')).toBeInTheDocument();
  expect(
    within(ntp).getByText(/The server reads the time but cannot set it; the host does\./),
  ).toBeInTheDocument();
  expect(within(form).getByRole('radio', { name: 'Sync from the server' })).toBeChecked();
  expect(within(form).queryByRole('textbox', { name: 'NTP server' })).not.toBeInTheDocument();
});

test('changing the zone saves the setting and every visible time follows', async () => {
  const user = userEvent.setup();
  renderPage();
  const form = await screen.findByRole('form', { name: 'Time' });
  await waitFor(() => {
    expect(screen.getByTestId('probe')).toHaveTextContent('15:05');
  });

  await user.click(within(form).getByRole('button', { name: /^Time zone/ }));
  const dialog = await screen.findByRole('dialog', { name: 'Time zone' });
  await user.type(within(dialog).getByRole('searchbox', { name: 'Search time zones' }), 'tokyo');
  await user.click(within(dialog).getByRole('button', { name: /Asia\/Tokyo|Asia Tokyo/ }));
  await user.click(within(form).getByRole('radio', { name: '12-hour' }));
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(screen.getByTestId('probe')).toHaveTextContent(/12:05\sAM/);
  });
  expect(within(form).getByRole('button', { name: /^Time zone/ })).toHaveTextContent('Asia/Tokyo');
});

test('an ntp server that did not answer says so and nothing else breaks', async () => {
  renderPage((time) => ({
    ...time,
    ntp: { server: '', state: 'no-answer', offsetMs: null, answeredAt: null },
  }));
  const form = await screen.findByRole('form', { name: 'Time' });
  const ntp = await within(form).findByRole('region', { name: 'NTP status' });
  await waitFor(() => {
    expect(within(ntp).getByText('The server did not answer')).toBeInTheDocument();
  });
  expect(within(ntp).getByText('Public pool')).toBeInTheDocument();
  expect(within(ntp).getByText('Never')).toBeInTheDocument();
  expect(within(form).getByRole('button', { name: /^Time zone/ })).toBeEnabled();
  const user = userEvent.setup();
  await user.click(within(form).getByRole('radio', { name: 'Use NTP server' }));
  expect(within(form).getByRole('textbox', { name: 'NTP server' })).toBeInTheDocument();
});

test('a bad ntp host name shows the servers refusal on its row and saves nothing', async () => {
  const user = userEvent.setup();
  renderPage();
  const form = await screen.findByRole('form', { name: 'Time' });
  await user.click(within(form).getByText('Use NTP server', { exact: true }));
  const field = await within(form).findByRole('textbox', { name: 'NTP server' });
  await user.type(field, 'https://not a host');
  await user.click(screen.getByRole('button', { name: 'Save' }));
  const row = field.closest('[data-setting-row]') as HTMLElement;
  expect(
    await within(row).findByText(
      'Must be a host name or an IP address, without a scheme, a port or a login.',
    ),
  ).toBeInTheDocument();
  expect(field).toHaveAttribute('aria-invalid', 'true');
  expect(screen.queryByText('Settings saved')).not.toBeInTheDocument();
});

test('the page is hidden from a user who is not an admin', async () => {
  renderPage(undefined, {
    id: 'ben',
    name: 'Ben',
    email: null,
    level: 'custom',
    permissions: ['live'],
    isAdmin: false,
    mustChangePassword: false,
  });
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).queryByRole('link', { name: 'Time' })).not.toBeInTheDocument();
  // They still get the formats.
  await waitFor(() => {
    expect(screen.getByTestId('probe')).toHaveTextContent('15:05');
  });
});

test('the page has no accessibility violations', async () => {
  const { container } = renderPage();
  await screen.findByRole('form', { name: 'Time' });
  const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false } } });
  expect(result.violations).toEqual([]);
});
