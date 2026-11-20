import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../../App';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { WithTopBar } from '../../test/withTopBar';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets, fakeSourceClass } from '../../video/fakes';
import { Live } from '../Live';

/*
 * The camera picker in Live's top bar: only on one camera on a
 * phone held upright, and a pick switches as a swipe does, Playback keeping its moment.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const AT = NOW - 3 * 60 * 60_000;

/** `PHONE_UPRIGHT_QUERY` holds (with every narrower query) when `upright`, nothing otherwise. */
function phoneUpright(upright: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: upright && query.includes('max-width: 599px'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

function renderLive(hash: string) {
  window.location.hash = hash;
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <LiveSocketContext value={fakeSockets().create}>
        <WithTopBar>
          <LiveRoute />
        </WithTopBar>
      </LiveSocketContext>
    </ApiContext>,
  );
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.localStorage.clear();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.localStorage.clear();
  window.location.hash = '';
});

test('no picker on the grid of a phone held upright', async () => {
  phoneUpright(true);
  renderLive('#/live');
  await screen.findByRole('list', { name: 'Cameras' });
  expect(screen.queryByRole('button', { name: /Choose a camera$/ })).toBeNull();
});

test('no picker on one camera when the phone is not upright', async () => {
  phoneUpright(false);
  renderLive('#/live/gate');
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  expect(screen.queryByRole('button', { name: /Choose a camera$/ })).toBeNull();
});

test('a pick in Playback opens the other camera at the same moment', async () => {
  phoneUpright(true);
  const user = userEvent.setup();
  renderLive(`#/live/gate?at=${String(AT)}`);
  const button = await screen.findByRole('button', { name: 'Gate. Choose a camera' });
  await user.click(button);
  await user.click(
    within(screen.getByRole('dialog', { name: 'Cameras' })).getByRole('button', { name: 'Yard' }),
  );
  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live/yard?at=${String(AT)}`);
  });
  expect(await screen.findByRole('button', { name: 'Yard. Choose a camera' })).toBeVisible();
});
