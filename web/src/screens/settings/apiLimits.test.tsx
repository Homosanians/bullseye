import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { english } from '../../i18n/generated/english';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../Settings';

/*
 * What an access token may ask for, at the foot of Settings › API: three settings of the server's in an Advanced card, which
 * save with the page's Save as every setting does.
 */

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

function renderSettings() {
  const box = createMockControlPlane(Date.now());
  const patches: string[] = [];
  const fetch: Fetch = (input, init) => {
    if (init?.method === 'PATCH' && typeof init.body === 'string') patches.push(init.body);
    return box.fetch(input, init);
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
  return patches;
}

beforeEach(() => {
  window.location.hash = '#/settings/api';
});

test('the three limits stand in a closed Advanced card with what the server starts with', async () => {
  const user = userEvent.setup();
  renderSettings();

  const advanced = await screen.findByRole('button', { name: 'Advanced' });
  expect(advanced).toHaveAttribute('aria-expanded', 'false');
  await user.click(advanced);

  for (const [label, value, min, max] of [
    ['Requests a minute', 120, '10', '6000'],
    ['Pictures at once', 2, '1', '8'],
    ['Event streams of a token', 4, '1', '32'],
  ] as const) {
    const field = screen.getByRole('spinbutton', { name: label });
    expect(field).toHaveValue(value);
    expect(field).toHaveAttribute('min', min);
    expect(field).toHaveAttribute('max', max);
  }
});

test("a limit is saved with the page's Save", async () => {
  const user = userEvent.setup();
  const patches = renderSettings();
  await user.click(await screen.findByRole('button', { name: 'Advanced' }));

  const field = screen.getByRole('spinbutton', { name: 'Requests a minute' });
  await user.clear(field);
  await user.type(field, '300');
  await user.click(screen.getByRole('button', { name: 'Save' }));

  await waitFor(() => {
    expect(patches).toHaveLength(1);
  });
  expect(JSON.parse(patches[0] ?? '{}')).toMatchObject({
    values: { 'api.requests_per_minute': 300 },
  });
});

test('the search finds a limit, and leads to it', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/settings?q=requests%20a%20minute';
  renderSettings();

  const results = await screen.findByRole('list', { name: 'Settings found' });
  expect(
    await within(results).findByRole('spinbutton', { name: 'Requests a minute' }),
  ).toBeVisible();
  await user.click(within(results).getByRole('link', { name: /API/ }));

  await waitFor(() => {
    expect(window.location.hash).toBe('#/settings/api');
  });
  await waitFor(() => {
    expect(screen.getByRole('spinbutton', { name: 'Requests a minute' })).toHaveFocus();
  });
});

test('the search finds the access tokens, which are no setting', async () => {
  window.location.hash = '#/settings?q=access%20token';
  renderSettings();

  const links = await screen.findAllByRole('link', { name: /Access tokens/ });
  expect(links[0]).toHaveAttribute('href', '#/settings/api');
});

test('the help of Pictures at once says that more are refused, not that they wait', () => {
  expect(english.core.accessTokens.picturesInfo).toContain('refused');
  expect(english.core.accessTokens.picturesInfo).not.toContain('wait');
});
