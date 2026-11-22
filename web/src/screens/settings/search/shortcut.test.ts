import { expect, test } from 'vitest';
import { isSearchShortcut } from './shortcut';

const key = (init: KeyboardEventInit) => new KeyboardEvent('keydown', init);

test('Ctrl+K and Cmd+K open the search', () => {
  expect(isSearchShortcut(key({ key: 'k', code: 'KeyK', ctrlKey: true }))).toBe(true);
  expect(isSearchShortcut(key({ key: 'k', code: 'KeyK', metaKey: true }))).toBe(true);
  expect(isSearchShortcut(key({ key: 'K', code: 'KeyK', ctrlKey: true }))).toBe(true);
});

test('the K key opens it with another keyboard layout on, by its place', () => {
  expect(isSearchShortcut(key({ key: 'л', code: 'KeyK', ctrlKey: true }))).toBe(true);
  // A Latin layout goes by the keycap: Dvorak's K is on the V key.
  expect(isSearchShortcut(key({ key: 'k', code: 'KeyV', ctrlKey: true }))).toBe(true);
  expect(isSearchShortcut(key({ key: 'j', code: 'KeyK', ctrlKey: true }))).toBe(false);
});

test('K alone, or with other modifiers, does not', () => {
  expect(isSearchShortcut(key({ key: 'k', code: 'KeyK' }))).toBe(false);
  expect(isSearchShortcut(key({ key: 'k', code: 'KeyK', ctrlKey: true, shiftKey: true }))).toBe(
    false,
  );
  expect(isSearchShortcut(key({ key: 'k', code: 'KeyK', ctrlKey: true, altKey: true }))).toBe(
    false,
  );
  expect(isSearchShortcut(key({ key: 'j', code: 'KeyJ', ctrlKey: true }))).toBe(false);
});
