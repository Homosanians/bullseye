import { render, screen } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { stubViewportWidth } from '../test/viewport';
import { Settings } from './Settings';

const subscribe = (onChange: () => void) => {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
};

function Routed() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Settings path={hash.replace(/^#\/settings\/?/, '')} />;
}

afterEach(() => {
  window.location.hash = '';
  vi.unstubAllGlobals();
});

function openYard() {
  window.location.hash = '#/settings/cameras/yard/settings';
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(Date.now()).fetch })}>
      <Routed />
    </ApiContext>,
  );
}

test('in Settings › Cameras the camera panel docks only where the page keeps 600 px beside it', async () => {
  // 1440: rail, menu and padding 346 + the 560 px panel leave the page 534 px: over the page.
  stubViewportWidth(1440);
  openYard();
  expect(await screen.findByRole('dialog', { name: 'Yard' }, { timeout: 5_000 })).toBeVisible();
});

test('in Settings › Cameras the camera panel docks beside the page from 1506 px', async () => {
  stubViewportWidth(1600);
  openYard();
  expect(
    await screen.findByRole('complementary', { name: 'Yard' }, { timeout: 5_000 }),
  ).toBeVisible();
});
