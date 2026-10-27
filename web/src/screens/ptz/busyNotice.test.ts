/*
 * PTZ round 2: "another user is controlling" was shown for the box's own work, with nobody else there. It is said only for another person now.
 */
import { expect, test } from 'vitest';
import { BUSY_NOTICE, busyNotice } from './usePtz';

test('only another person is another user', () => {
  expect(busyNotice('person')).toBe(BUSY_NOTICE);
  expect(BUSY_NOTICE).toBe('Another user is controlling this camera');
  for (const by of ['rule', 'test', 'action', 'system', null]) {
    expect(busyNotice(by)).not.toBe(BUSY_NOTICE);
  }
});

test('the person in another tab, their own test and the box at work are each said as such', () => {
  expect(busyNotice('person', true)).toBe('You are controlling this camera in another tab');
  expect(busyNotice('test')).toBe('The PTZ test is running on this camera');
  expect(busyNotice('action')).toBe('Another PTZ action is still running on this camera');
  expect(busyNotice('rule')).toBe('A rule is controlling this camera');
});
