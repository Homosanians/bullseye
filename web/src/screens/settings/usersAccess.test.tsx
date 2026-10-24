import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Me } from '../../api/types';
import { ADMIN_ME, AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';
import { UsersSection } from './UsersSection';

beforeEach(() => {
  window.location.hash = '#/settings/users';
});

afterEach(() => {
  cleanup();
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
