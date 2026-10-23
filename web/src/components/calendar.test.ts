import { expect, test } from 'vitest';
import { addDays, addMonths, firstDayOfWeek, monthGrid, weekdayOf } from './calendar';

// The first of these months fell on a Sunday, Monday, ... Saturday in 2026.
const MONTHS_BY_FIRST_WEEKDAY: [name: string, year: number, month: number, weekday: number][] = [
  ['Sunday', 2026, 2, 0],
  ['Monday', 2026, 6, 1],
  ['Tuesday', 2026, 9, 2],
  ['Wednesday', 2026, 4, 3],
  ['Thursday', 2026, 10, 4],
  ['Friday', 2026, 5, 5],
  ['Saturday', 2026, 8, 6],
];

test.each(MONTHS_BY_FIRST_WEEKDAY)(
  'a month that starts on a %s is six weeks with its first day in the right column',
  (_name, year, month, weekday) => {
    for (const firstDay of [0, 1]) {
      const grid = monthGrid(year, month, firstDay);
      const first = grid.findIndex((day) => day.inMonth);

      expect(grid).toHaveLength(42);
      expect(first).toBe((weekday - firstDay + 7) % 7);
      expect(weekdayOf(grid[0]?.value ?? '')).toBe(firstDay);
      // The month runs on without a gap, and what follows it is the next month.
      const inMonth = grid.filter((day) => day.inMonth);
      expect(inMonth.map((day) => day.value)).toEqual(
        inMonth.map((_day, index) => addDays(inMonth[0]?.value ?? '', index)),
      );
      expect(grid.at(-1)?.inMonth).toBe(false);
    }
  },
);

test('the grid of a month holds the days of its neighbours around it', () => {
  const grid = monthGrid(2026, 10, 0);

  expect(grid[0]?.value).toBe('2026-09-27');
  expect(grid[4]).toEqual({ value: '2026-10-01', inMonth: true });
  expect(grid[41]?.value).toBe('2026-11-07');
});

test('a month is added to without leaving the day past the end of the month', () => {
  expect(addMonths('2026-01-31', 1)).toBe('2026-02-28');
  expect(addMonths('2026-03-31', -1)).toBe('2026-02-28');
  expect(addMonths('2026-12-15', 1)).toBe('2027-01-15');
  expect(addMonths('2026-01-15', -1)).toBe('2025-12-15');
  expect(addMonths('2026-10-13', 12)).toBe('2027-10-13');
});

test('the first day of the week is the locale’s', () => {
  expect(firstDayOfWeek('en-US')).toBe(0);
  expect(firstDayOfWeek('en-GB')).toBe(1);
  expect(firstDayOfWeek('de-DE')).toBe(1);
  expect(firstDayOfWeek('not a locale')).toBe(0);
});
