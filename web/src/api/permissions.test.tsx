import { render, screen } from '@testing-library/react';
import { expect, test, vi } from 'vitest';
import { hasPermission, meets, MeContext } from './permissions';
import type { Me } from './types';

// The real hook: the test setup replaces the module's one with an administrator for a screen on its own.
const { usePermissions } = await vi.importActual<typeof import('./permissions')>('./permissions');

const liveOnly: Me = {
  id: 'ben',
  name: 'Ben',
  email: null,
  level: 'liveOnly',
  permissions: ['live'],
  isAdmin: false,
  mustChangePassword: false,
};
const admin: Me = { ...liveOnly, id: 'you', level: 'full', permissions: [], isAdmin: true };

function Probe() {
  const { has, isAdmin } = usePermissions();
  return (
    <p>
      {has('playback') ? 'may play' : 'may not play'}, {isAdmin ? 'admin' : 'not admin'}
    </p>
  );
}

test('a permission is held by the list of the user, or by being an administrator', () => {
  expect(hasPermission(liveOnly, 'live')).toBe(true);
  expect(hasPermission(liveOnly, 'playback')).toBe(false);
  expect(hasPermission(admin, 'removeDevice')).toBe(true);
  expect(hasPermission(null, 'live')).toBe(false);
});

test('an area or a section asks for nothing, a permission or an administrator', () => {
  expect(meets(null, undefined)).toBe(true);
  expect(meets(liveOnly, 'playback')).toBe(false);
  expect(meets(liveOnly, 'admin')).toBe(false);
  expect(meets(admin, 'admin')).toBe(true);
  expect(meets(null, 'admin')).toBe(false);
});

test('nobody signed in may do nothing, and a screen with no provider above it, too', () => {
  const { rerender } = render(
    <MeContext value={null}>
      <Probe />
    </MeContext>,
  );
  expect(screen.getByText('may not play, not admin')).toBeInTheDocument();

  rerender(<Probe />);
  expect(screen.getByText('may not play, not admin')).toBeInTheDocument();

  rerender(
    <MeContext value={liveOnly}>
      <Probe />
    </MeContext>,
  );
  expect(screen.getByText('may not play, not admin')).toBeInTheDocument();
});
