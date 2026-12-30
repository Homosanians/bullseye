import { expect, test } from 'vitest';
import { FILTER_SYSTEM_PREFIX, type Device, type SavedFilter } from '../../api/types';
import { groupsByCamera, noticeRows, plainFilterName } from './notificationRows';

/* The camera and recording health notices among the box's own rows. */

const system = (trigger: string): SavedFilter =>
  ({
    id: trigger,
    name: trigger,
    builtIn: `${FILTER_SYSTEM_PREFIX}${trigger}`,
    ownerUserId: null,
    conditions: null,
  }) as unknown as SavedFilter;

test('a health notice is named in plain words, never by its trigger', () => {
  expect(plainFilterName(system('camera_stream_down'))).toBe('Camera stream down');
  expect(plainFilterName(system('recording_degraded_ended'))).toBe('Recording full quality again');
  expect(plainFilterName(system('cameras_down_together'))).toBe('Cameras down together');
});

test('cameras down together is about the box, never under a camera; a camera health notice is under each camera', () => {
  const filters = [
    system('cameras_down_together'),
    system('cameras_down_together_ended'),
    system('camera_stream_down'),
  ];
  const rows = noticeRows(filters, undefined, new Map(), new Map());
  const devices = [{ id: 'gate', name: 'Gate' }] as unknown as Device[];

  const groups = groupsByCamera(rows, devices);

  expect(groups.map((group) => group.label)).toEqual(['Bullseye', 'Gate']);
  expect(groups[0]?.rows.map((row) => row.name)).toEqual([
    'Cameras down together',
    'Cameras back together',
  ]);
  expect(groups[1]?.rows.map((row) => row.name)).toEqual(['Camera stream down']);
});

test('an access token about to expire is about Bullseye, in plain words, never under a camera', () => {
  expect(plainFilterName(system('access_token_expiring'))).toBe('Access token expiring');
  const rows = noticeRows([system('access_token_expiring')], undefined, new Map(), new Map());
  const devices = [{ id: 'gate', name: 'Gate' }] as unknown as Device[];

  expect(
    groupsByCamera(rows, devices).map((group) => [group.label, group.rows.map((row) => row.name)]),
  ).toEqual([['Bullseye', ['Access token expiring']]]);
});
