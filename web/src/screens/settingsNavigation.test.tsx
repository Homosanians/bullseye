import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { render, screen, within } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { stubViewportWidth } from '../test/viewport';
import { Settings } from './Settings';

afterEach(() => {
  vi.unstubAllGlobals();
});

function renderSettings(path: string) {
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(Date.now()).fetch })}>
      <Settings path={path} />
    </ApiContext>,
  );
}

test('below 800 px the settings open on their list of sections, none of them current', async () => {
  stubViewportWidth(799);
  renderSettings('');
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).queryByRole('link', { current: 'page' })).toBeNull();
});

test('from 800 px the settings open on their first section beside the menu', async () => {
  stubViewportWidth(800);
  renderSettings('');
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).getByRole('link', { current: 'page' })).toHaveTextContent('General');
});

test('the list-then-page layout of the settings holds below 800 px, not only on a phone', () => {
  const layoutCss = readFileSync(
    join(__dirname, '../components/SettingsLayout.module.css'),
    'utf8',
  );
  expect(layoutCss).toMatch(/@media \(max-width: 799px\)/);
  expect(layoutCss).not.toMatch(/@media \(max-width: 599px\)/);
});
