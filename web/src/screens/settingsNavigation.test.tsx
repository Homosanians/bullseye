import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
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

test('below 820 px the settings open on their list of sections, none of them current', async () => {
  stubViewportWidth(819);
  renderSettings('');
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).queryByRole('link', { current: 'page' })).toBeNull();
});

test('from 820 px the settings open on their first section beside the menu', async () => {
  stubViewportWidth(820);
  renderSettings('');
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  expect(within(menu).getByRole('link', { current: 'page' })).toHaveTextContent('General');
});

test('the list-then-page layout of the settings holds below 820 px, not only on a phone', () => {
  const layoutCss = readFileSync(
    join(__dirname, '../components/SettingsLayout.module.css'),
    'utf8',
  );
  expect(layoutCss).toMatch(/@media \(max-width: 819px\)/);
  expect(layoutCss).not.toMatch(/@media \(max-width: 599px\)/);
});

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

test('on the list-then-page view a chosen section takes the focus on its heading, and back gives it to its link', async () => {
  stubViewportWidth(700);
  window.location.hash = '#/settings';
  const user = userEvent.setup();
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(Date.now()).fetch })}>
      <Routed />
    </ApiContext>,
  );
  const menu = await screen.findByRole('navigation', { name: 'Settings' });
  await user.click(within(menu).getByRole('link', { name: 'Recording' }));
  const heading = await screen.findByRole('heading', { name: 'Recording', level: 2 });
  expect(heading).toHaveAttribute('tabindex', '-1');
  expect(heading).toHaveFocus();

  // "All settings": back on the list, the section's link has the focus.
  // Shown by a media query, which jsdom does not apply: found by its words.
  await user.click(screen.getByText('All settings').closest('a') as HTMLElement);
  expect(within(menu).getByRole('link', { name: 'Recording' })).toHaveFocus();

  // The browser's Back does the same.
  await user.click(within(menu).getByRole('link', { name: 'Storage & Retention' }));
  expect(
    await screen.findByRole('heading', { name: 'Storage & Retention', level: 2 }),
  ).toHaveFocus();
  act(() => {
    window.location.hash = '#/settings';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });
  expect(within(menu).getByRole('link', { name: 'Storage & Retention' })).toHaveFocus();
  window.location.hash = '';
});
