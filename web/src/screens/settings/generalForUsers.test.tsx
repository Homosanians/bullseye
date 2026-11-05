import { render, screen } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { Me } from '../../api/types';
import { AsAdmin, ADMIN_ME } from '../../test/asAdmin';
import { Settings } from '../Settings';

/*
 * Settings › General for a user who is not an admin: this browser's own
 * cards, and nothing of the box's settings, which are an admin's (403 to others).
 */

const LIVE_ONLY: Me = {
  ...ADMIN_ME,
  id: 'ben',
  name: 'Ben',
  isAdmin: false,
  level: 'custom',
  permissions: ['live'],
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

beforeEach(() => {
  window.location.hash = '#/settings/general';
});

afterEach(() => {
  window.location.hash = '';
});

test('a user who is not an admin opens General: the theme, and none of the box settings', async () => {
  const box = createMockControlPlane(Date.now(), { as: 'live' });
  const forbidden: Fetch = (input, init) =>
    input.replace(/^api\/v1\//, '') === 'settings' && (init?.method ?? 'GET') === 'GET'
      ? Promise.resolve(
          new Response(JSON.stringify({ status: 403, title: 'Forbidden' }), {
            status: 403,
            headers: { 'content-type': 'application/problem+json' },
          }),
        )
      : box.fetch(input, init);
  render(
    <ApiContext value={createApiClient({ fetch: forbidden })}>
      <AsAdmin me={LIVE_ONLY}>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );

  expect(await screen.findByRole('radiogroup', { name: 'Theme' })).toBeVisible();
  expect(screen.queryByText('Loading settings…')).toBeNull();
  expect(screen.queryByText(/Jurisdiction preset/)).toBeNull();
  expect(screen.queryByText('Live view')).toBeNull();
});
