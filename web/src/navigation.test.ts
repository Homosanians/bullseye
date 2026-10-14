import { afterEach, expect, test, vi } from 'vitest';
import { navigate, replaceAddress, setNavigationGuard } from './navigation';

afterEach(() => {
  setNavigationGuard(null);
  window.history.replaceState(null, '', '#/');
});

function hashChange() {
  const event = new HashChangeEvent('hashchange');
  window.dispatchEvent(event);
}

test('a replaced address adds no history entry and fires no hashchange', () => {
  window.history.replaceState(null, '', '#/devices');
  const length = window.history.length;
  const heard = vi.fn();
  window.addEventListener('hashchange', heard);

  replaceAddress('#/devices?status=online');

  expect(window.location.hash).toBe('#/devices?status=online');
  expect(window.history.length).toBe(length);
  expect(heard).not.toHaveBeenCalled();
  window.removeEventListener('hashchange', heard);
});

test('a refused change puts back the replaced address, not the one before it', () => {
  window.history.replaceState(null, '', '#/devices/gate');
  setNavigationGuard({ allow: () => false, dirty: () => true });
  replaceAddress('#/devices/gate?status=offline');

  // As a click on a link does: the address changes first, then the event comes.
  window.history.replaceState(null, '', '#/live');
  hashChange();

  expect(window.location.hash).toBe('#/devices/gate?status=offline');
});

test('navigate with force passes the guard', () => {
  window.history.replaceState(null, '', '#/devices');
  const allow = vi.fn(() => false);
  setNavigationGuard({ allow, dirty: () => true });

  navigate('#/live', { force: true });
  hashChange();

  expect(allow).not.toHaveBeenCalled();
  expect(window.location.hash).toBe('#/live');
});
