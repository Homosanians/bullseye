import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { getKeepSubOpen, setKeepSubOpen } from './keepSubOpen';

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
