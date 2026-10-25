import { expect, test } from 'vitest';
import { DEVICE_STATUSES } from '../api/types';
import { isUnreachable, statusDot, statusWord } from './deviceLook';
import { statusLabel } from './format';

test.each([
  ['online', 'success', 'success', 'Online'],
  ['connecting', 'info', 'info', 'Connecting'],
  ['unreachable', 'neutral', 'muted', 'Unreachable'],
  ['needs-attention', 'danger', 'danger', 'Needs attention'],
  ['disabled', 'neutral', 'muted', 'Off'],
  ['unknown', 'neutral', 'muted', 'Unknown'],
] as const)('%s has the dot %s, the word colour %s and the word %s', (status, dot, word, label) => {
  expect(statusDot(status)).toBe(dot);
  expect(statusWord(status)).toBe(word);
  expect(statusLabel(status)).toBe(label);
});

test('only what a user has to fix is red, and only a camera in progress is blue', () => {
  const red = DEVICE_STATUSES.filter((status) => statusDot(status) === 'danger');
  const blue = DEVICE_STATUSES.filter((status) => statusDot(status) === 'info');
  expect(red).toEqual(['needs-attention']);
  expect(blue).toEqual(['connecting']);
});

test('a state this build does not know is grey and shows the word the server sent', () => {
  expect(statusDot('asleep')).toBe('neutral');
  expect(statusWord('asleep')).toBe('muted');
  expect(statusLabel('asleep')).toBe('asleep');
  // Not an own property of the label table.
  expect(statusLabel('constructor')).toBe('constructor');
});

test('a live tile says offline for an unreachable camera or one that needs attention, not for one that is starting', () => {
  expect(isUnreachable('unreachable')).toBe(true);
  expect(isUnreachable('needs-attention')).toBe(true);
  expect(isUnreachable('connecting')).toBe(false);
  expect(isUnreachable('disabled')).toBe(false);
  expect(isUnreachable('online')).toBe(false);
});
