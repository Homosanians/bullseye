import { afterEach, expect, test, vi } from 'vitest';
import { setBoxFormat } from '../time/boxTime';
import { formatWhen } from './logLabels';

const NOW = Date.parse('2026-10-24T12:00:00Z');

afterEach(() => {
  setBoxFormat(null);
  vi.restoreAllMocks();
});

test('A moment of today, of yesterday and of an earlier day is said as such in the box zone', () => {
  setBoxFormat({ zone: 'UTC', clockFormat: '24h', dateFormat: 'dmy' });

  expect(formatWhen('2026-10-24T09:02:10Z', NOW)).toBe('Today at 09:02:10');
  expect(formatWhen('2026-10-23T23:59:59Z', NOW)).toBe('Yesterday at 23:59:59');
  expect(formatWhen('2026-10-12T15:15:54Z', NOW)).toMatch(/^12 Oct.* at 15:15:54$/);
});

test('A long log reuses its date formats instead of making new ones for every row', () => {
  setBoxFormat({ zone: 'Europe/Berlin', clockFormat: '24h', dateFormat: 'dmy' });
  const made = vi.spyOn(Intl, 'DateTimeFormat');

  for (let row = 0; row < 1000; row++) {
    formatWhen(new Date(NOW - row * 600_000).toISOString(), NOW);
  }

  // One of each format at most (day, clock, date), never one a row.
  expect(made.mock.calls.length).toBeLessThanOrEqual(3);
});
