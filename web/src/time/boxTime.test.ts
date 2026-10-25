import { afterEach, expect, test } from 'vitest';
import { formatClock, formatDate, formatDateTime, setBoxFormat, zoneOffsetLabel } from './boxTime';

// 15:05:09 UTC on 13 October 2026.
const AT = Date.UTC(2026, 9, 13, 15, 5, 9);

afterEach(() => {
  setBoxFormat(null);
});

test('a time shows in the server zone, not the browsers', () => {
  setBoxFormat({ zone: 'Asia/Tokyo', clockFormat: '24h', dateFormat: 'dmy' });
  expect(formatClock(AT)).toBe('00:05');
  expect(formatDate(AT)).toBe('14/10/2026');
  setBoxFormat({ zone: 'America/Los_Angeles', clockFormat: '24h', dateFormat: 'dmy' });
  expect(formatClock(AT)).toBe('08:05');
  expect(zoneOffsetLabel('Asia/Kolkata', AT)).toBe('UTC+5:30');
});

test('the 12 hour clock and the 24 hour clock differ only in the hour field and the marker', () => {
  setBoxFormat({ zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' });
  expect(formatClock(AT)).toBe('15:05');
  expect(formatClock(AT, { seconds: true })).toBe('15:05:09');
  setBoxFormat({ zone: 'UTC', clockFormat: '12h', dateFormat: 'dmy' });
  expect(formatClock(AT)).toMatch(/^3:05\sPM$/);
  expect(formatClock(AT, { seconds: true })).toMatch(/^3:05:09\sPM$/);
  expect(
    formatClock(Date.UTC(2026, 9, 13, 0, 5), {
      format: { zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' },
    }),
  ).toBe('00:05');
});

test('the three date orders give day month year, month day year and year month day', () => {
  const format = (dateFormat: 'dmy' | 'mdy' | 'ymd') => ({
    zone: 'UTC',
    clockFormat: '24h' as const,
    dateFormat,
  });
  expect(formatDate(AT, { format: format('dmy') })).toBe('13/10/2026');
  expect(formatDate(AT, { format: format('mdy') })).toBe('10/13/2026');
  expect(formatDate(AT, { format: format('ymd') })).toBe('2026-10-13');
  expect(formatDateTime(AT, { format: format('ymd') })).toBe('2026-10-13, 15:05');
});

test('before the first answer the helpers use the browsers locale and do not throw', () => {
  setBoxFormat(null);
  expect(formatClock(AT)).not.toBe('');
  expect(formatDate(AT)).toContain('2026');
  expect(formatDateTime(AT, { seconds: true })).toContain('2026');
  expect(formatClock('2026-10-13T15:05:09Z')).not.toBe('');
});
