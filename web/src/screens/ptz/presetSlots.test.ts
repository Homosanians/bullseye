import { expect, test } from 'vitest';
import { slotHolder, suggestSlot } from './presetSlots';

test('a camera with no slots yet is offered slot 1', () => {
  expect(suggestSlot([], 0)).toBe('1');
  expect(suggestSlot([], 16)).toBe('1');
});

test('numbered slots get the lowest free number, gaps first', () => {
  expect(suggestSlot(['1', '2'], 16)).toBe('3');
  expect(suggestSlot(['1', '3', '4'], 16)).toBe('2');
  expect(suggestSlot(['2', '12'], 0)).toBe('1');
});

test('the number never passes the camera’s slot count, and a full camera gets no suggestion', () => {
  expect(suggestSlot(['1', '2', '3'], 3)).toBe('');
  expect(suggestSlot(['1', '2'], 3)).toBe('3');
  // No count known: no cap.
  expect(suggestSlot(['1', '2', '3'], 0)).toBe('4');
});

test('slots with one prefix keep it and its zero padding', () => {
  expect(suggestSlot(['Preset001', 'Preset003'], 255)).toBe('Preset002');
  expect(suggestSlot(['Preset001', 'Preset002'], 255)).toBe('Preset003');
  expect(suggestSlot(['P1', 'P2'], 0)).toBe('P3');
  expect(suggestSlot(['001', '002'], 0)).toBe('003');
});

test('anything else lets the camera pick', () => {
  expect(suggestSlot(['Door', '1'], 16)).toBe('');
  expect(suggestSlot(['Preset001', 'Pos002'], 16)).toBe('');
  expect(suggestSlot(['3f2a-77'], 16)).toBe('');
});

test('a slot is held by the listed preset with that token, not by one the camera no longer lists', () => {
  const presets = [
    { token: '1', missing: false, name: 'Door' },
    { token: '2', missing: true, name: 'Gate' },
    { token: null, missing: false, name: 'Spot' },
  ];
  expect(slotHolder(presets, ' 1 ')?.name).toBe('Door');
  expect(slotHolder(presets, '2')).toBeUndefined();
  expect(slotHolder(presets, '')).toBeUndefined();
});
