import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { getKeepSubOpen, setKeepSubOpen, useKeepSubOpen } from './keepSubOpen';

beforeEach(() => {
  window.localStorage.clear();
  setKeepSubOpen(false);
});

afterEach(() => {
  vi.restoreAllMocks();
});

test('keeping sub streams open is off until the viewer turns it on', () => {
  window.localStorage.clear();
  expect(getKeepSubOpen()).toBe(false);
});

test('the choice survives a reload because the browser keeps it', () => {
  setKeepSubOpen(true);
  expect(window.localStorage.getItem('bullseye.keepSubOpen')).toBe('1');
  expect(getKeepSubOpen()).toBe(true);
  setKeepSubOpen(false);
  expect(window.localStorage.getItem('bullseye.keepSubOpen')).toBe('0');
});

test('a browser that will not keep the choice still holds it for the page', () => {
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
    throw new Error('blocked');
  });
  setKeepSubOpen(true);
  expect(getKeepSubOpen()).toBe(true);
});

test('a browser that keeps reading while it refuses to write still gives the page its own answer', () => {
  vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
    throw new Error('full');
  });
  setKeepSubOpen(true);
  expect(getKeepSubOpen()).toBe(true);
});

test('a change in another tab of the browser is picked up, and the browser is read once per change', () => {
  const { result } = renderHook(() => useKeepSubOpen());
  expect(result.current[0]).toBe(false);
  const read = vi.spyOn(Storage.prototype, 'getItem');

  act(() => {
    window.localStorage.setItem('bullseye.keepSubOpen', '1');
    window.dispatchEvent(new StorageEvent('storage', { key: 'bullseye.keepSubOpen' }));
  });
  expect(result.current[0]).toBe(true);
  // Rendering again reads nothing more.
  const reads = read.mock.calls.length;
  act(() => undefined);
  expect(read.mock.calls.length).toBe(reads);
});
