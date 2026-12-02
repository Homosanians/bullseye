import { act, render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import { createApiClient } from './api/client';
import { ApiContext } from './api/context';
import { createMockControlPlane } from './api/mock';
import { App } from './App';

// The Cases screen breaks here.
vi.mock('./screens/Cases', () => ({
  Cases: () => {
    throw new Error('the screen broke');
  },
}));

test('a screen that throws leaves the shell working, and another area clears the error', async () => {
  const log = vi.spyOn(console, 'error').mockImplementation(() => undefined);
  window.location.hash = '#/cases';
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane().fetch })}>
      <App />
    </ApiContext>,
  );

  // The screen loads when first opened (screens/areas.ts), then throws.
  expect(await screen.findByRole('alert')).toHaveTextContent('This screen stopped working');
  expect(screen.getByRole('navigation', { name: 'Main' })).toBeInTheDocument();
  expect(screen.getByRole('banner')).toBeInTheDocument();
  expect(screen.getByRole('link', { name: 'Cases' })).toHaveAttribute('aria-current', 'page');

  act(() => {
    window.location.hash = '#/devices';
    window.dispatchEvent(new HashChangeEvent('hashchange'));
  });

  expect(await screen.findByRole('table', { name: 'Devices' })).toBeInTheDocument();
  expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  log.mockRestore();
});
