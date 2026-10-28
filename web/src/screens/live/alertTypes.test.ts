import { expect, test } from 'vitest';
import type { BoxEventModel } from '../../api/types';
import { alertsSince, alertTypesOf, countsArePartial } from './alertTypes';

const event = (id: string, source: string, kind: string, start: string): BoxEventModel =>
  ({ id, source, kind, start, end: null, cameraId: 'gate' }) as unknown as BoxEventModel;

const midnight = Date.parse('2026-10-28T00:00:00Z');
const events = [
  event('a', 'onvif_profile_m', 'person', '2026-10-28T09:00:00Z'),
  event('b', 'onvif_profile_m', 'person', '2026-10-28T10:00:00Z'),
  event('c', 'onvif_profile_t', 'person', '2026-10-28T08:00:00Z'),
  event('d', 'onvif_profile_m', 'vehicle', '2026-10-28T11:00:00Z'),
  event('e', 'onvif_profile_m', 'vehicle', '2026-10-27T23:00:00Z'),
];

test('only today’s Alerts are kept, the newest first', () => {
  expect(alertsSince(events, midnight).map((one) => one.id)).toEqual(['d', 'b', 'a', 'c']);
});

test('each source and kind is a type of its own, never merged by its words', () => {
  const types = alertTypesOf(alertsSince(events, midnight));
  expect(types.map((type) => [type.key, type.count])).toEqual([
    ['onvif_profile_m.person', 2],
    expect.any(Array),
    expect.any(Array),
  ]);
  expect(types).toHaveLength(3);
  const persons = types.filter((type) => type.kind === 'person');
  expect(persons).toHaveLength(2);
  expect(new Set(persons.map((type) => type.label)).size).toBe(2);
});

test('the counts read "N+" only when the capped reading never reached yesterday', () => {
  const today = alertsSince(events, midnight);
  expect(countsArePartial(today, true, midnight)).toBe(true);
  expect(countsArePartial(events, true, midnight)).toBe(false);
  expect(countsArePartial(today, false, midnight)).toBe(false);
});
