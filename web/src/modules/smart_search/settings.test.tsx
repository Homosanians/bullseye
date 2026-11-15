import { render, screen, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { beforeEach, expect, test } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { AsAdmin } from '../../test/asAdmin';
import { Settings } from '../../screens/Settings';
import { CATALOG } from '../../screens/settings/search/catalog';

/*
 * Smart search's settings are the module's: the core draws none of them. Its switch
 * is on Settings › Modules; its card on Intelligence is its contribution, drawn only while it is on.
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

/** The Settings page on the demo box with the module's models; `on` switches it on everywhere. */
async function renderPage({ on }: { on: boolean }) {
  const box = createMockControlPlane(Date.now(), { modelsFor: ['smart_search'] });
  if (on) {
    await createApiClient({ fetch: box.fetch }).updateSettings({
      values: { 'analysis.smart_search': true },
    });
  }
  render(
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <AsAdmin>
        <Routed />
      </AsAdmin>
    </ApiContext>,
  );
}

beforeEach(() => {
  window.location.hash = '#/settings/intelligence';
});

test('smart search rows appear only while the module is on', async () => {
  await renderPage({ on: false });
  const detection = await screen.findByRole('region', { name: 'Detection' });
  await within(detection).findByRole('radiogroup', { name: 'Woken by' });
  expect(screen.queryByRole('region', { name: 'Smart search' })).toBeNull();
  expect(screen.queryByRole('spinbutton', { name: 'Minimum confidence' })).toBeNull();

  document.body.innerHTML = '';
  await renderPage({ on: true });
  const card = await screen.findByRole('region', { name: 'Smart search' });
  expect(within(card).getByRole('spinbutton', { name: 'Minimum confidence' })).toHaveValue(50);
  expect(within(card).getByRole('spinbutton', { name: 'Keep descriptions for' })).toHaveValue(0);
});

test('the core search catalogue names no smart search setting: the module brings its own', () => {
  expect(CATALOG.filter((entry) => entry.key.includes('smart_search'))).toEqual([]);
});
