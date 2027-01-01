import { afterEach, expect, test, vi } from 'vitest';
import { currentHash, navigate, replaceAddress, setNavigationGuard } from './navigation';

afterEach(async () => {
  // The changes a test made are still to be heard: the next test does not hear them.
  await new Promise((resolve) => setTimeout(resolve, 20));
  window.history.replaceState(null, '', '#/');
  setNavigationGuard(null);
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

/** Resolves with the next change of the address the shell hears. */
const heard = () =>
  new Promise<void>((resolve) => {
    window.addEventListener(
      'hashchange',
      () => {
        resolve();
      },
      { once: true },
    );
  });

test('a refused step is not made, and a refused link neither', async () => {
  navigate('#/devices/gate');
  await heard();
  const steps = window.history.length;
  const allow = vi.fn(() => false);
  setNavigationGuard({ allow, dirty: () => true });
  const link = document.body.appendChild(document.createElement('a'));
  link.href = '#/cases';

  navigate('#/live');
  link.click();

  expect(allow.mock.calls).toEqual([['#/live'], ['#/cases']]);
  expect(window.location.hash).toBe('#/devices/gate');
  expect(window.history.length).toBe(steps);
  link.remove();
});

test('a link let through is asked about once', async () => {
  const allow = vi.fn(() => true);
  setNavigationGuard({ allow, dirty: () => true });
  const link = document.body.appendChild(document.createElement('a'));
  link.href = '#/cases';
  const change = heard();
  link.click();
  await change;
  expect(window.location.hash).toBe('#/cases');
  expect(allow).toHaveBeenCalledTimes(1);
  link.remove();
});

test('while a refused Back is taken back, the address is still the one shown, and what is asked for waits', async () => {
  navigate('#/cases');
  await heard();
  navigate('#/devices');
  await heard();
  const shell = vi.fn();
  window.addEventListener('hashchange', shell);
  const refused = new Promise<string>((resolve) => {
    setNavigationGuard({
      allow: () => {
        // The listener takes the step back as soon as this has answered.
        queueMicrotask(() => {
          resolve(currentHash());
          replaceAddress('#/devices?status=offline');
          navigate('#/cases', { force: true });
        });
        return false;
      },
      dirty: () => true,
    });
  });
  window.history.back();
  expect(await refused).toBe('#/devices');

  await vi.waitFor(() => {
    expect(shell).toHaveBeenCalledTimes(1);
  });
  expect(window.location.hash).toBe('#/cases');
  setNavigationGuard(null);
  window.history.forward();
  await vi.waitFor(() => {
    expect(window.location.hash).toBe('#/devices?status=offline');
  });
  window.removeEventListener('hashchange', shell);
});
