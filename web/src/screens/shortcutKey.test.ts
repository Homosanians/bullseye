import { expect, test } from 'vitest';
import { shortcutKey } from './shortcutKey';

test('a Latin character is the one on the keycap, wherever its key is', () => {
  expect(shortcutKey({ key: 'l', code: 'KeyL' })).toBe('l');
  expect(shortcutKey({ key: 'L', code: 'KeyL' })).toBe('l');
  // German: "+" is on the BracketRight key; French AZERTY: "," is on KeyM; Dvorak: "k" is on KeyV.
  expect(shortcutKey({ key: '+', code: 'BracketRight' })).toBe('+');
  expect(shortcutKey({ key: ',', code: 'KeyM' })).toBe(',');
  expect(shortcutKey({ key: ';', code: 'Comma' })).toBe(';');
  expect(shortcutKey({ key: 'k', code: 'KeyV' })).toBe('k');
});

test('a layout that types another script falls back to the key’s place', () => {
  expect(shortcutKey({ key: 'д', code: 'KeyL' })).toBe('l');
  expect(shortcutKey({ key: 'В', code: 'KeyD' })).toBe('d');
  expect(shortcutKey({ key: 'б', code: 'Comma' })).toBe(',');
  expect(shortcutKey({ key: 'х', code: 'BracketLeft' })).toBe('[');
  expect(shortcutKey({ key: 'à', code: 'Digit0' })).toBe('0');
});

test('a named key is no shortcut character', () => {
  // The number pad's 0 with Num Lock off.
  expect(shortcutKey({ key: 'Insert', code: 'Numpad0' })).toBeNull();
  expect(shortcutKey({ key: 'Dead', code: 'BracketLeft' })).toBeNull();
  expect(shortcutKey({ key: 'Enter', code: 'Enter' })).toBeNull();
});
