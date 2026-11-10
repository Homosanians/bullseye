import { expect, test } from 'vitest';
import { clockText, daysOfRange, parseClockText, rangeOfDays } from './timeRange';

test('a time is typed on the box clock, 24 or 12 hours, and written back the same way', () => {
  expect(parseClockText('20:00')).toBe('20:00');
  expect(parseClockText('8:00 PM')).toBe('20:00');
  expect(parseClockText('8 pm')).toBe('20:00');
  expect(parseClockText('12:30 am')).toBe('00:30');
  expect(parseClockText('0830')).toBe('08:30');
  expect(parseClockText('')).toBe('');
  for (const bad of ['25:00', '8:75', '13 pm', 'soon']) expect(parseClockText(bad)).toBeNull();
  expect(clockText('20:00', true)).toBe('8:00 PM');
  expect(clockText('00:30', true)).toBe('12:30 AM');
  expect(clockText('20:00', false)).toBe('20:00');
});

const ZONE = 'Europe/Berlin';

test('whole days run from the start of the first to the start of the day after the last', () => {
  expect(
    rangeOfDays({ fromDay: '2026-11-05', toDay: '2026-11-10', fromTime: '', toTime: '' }, ZONE),
  ).toEqual({
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-10T23:00:00Z'),
  });
});

test('a range of whole days reads back as its days, with no times', () => {
  const range = {
    from: Date.parse('2026-11-04T23:00:00Z'),
    to: Date.parse('2026-11-10T23:00:00Z'),
  };
  expect(daysOfRange(range, ZONE)).toEqual({
    fromDay: '2026-11-05',
    toDay: '2026-11-10',
    fromTime: '',
    toTime: '',
  });
});

test('times are optional: either end may have one', () => {
  const days = { fromDay: '2026-11-05', toDay: '2026-11-10', fromTime: '20:00', toTime: '' };
  const range = rangeOfDays(days, ZONE);
  expect(range).toEqual({
    from: Date.parse('2026-11-05T19:00:00Z'),
    to: Date.parse('2026-11-10T23:00:00Z'),
  });
  expect(range && daysOfRange(range, ZONE)).toEqual(days);
  expect(
    rangeOfDays(
      { fromDay: '2026-11-05', toDay: '2026-11-10', fromTime: '', toTime: '02:30' },
      ZONE,
    ),
  ).toEqual({ from: Date.parse('2026-11-04T23:00:00Z'), to: Date.parse('2026-11-10T01:30:00Z') });
});

test('the day the clocks go back is 25 hours long', () => {
  const range = rangeOfDays(
    { fromDay: '2026-10-25', toDay: '2026-10-25', fromTime: '', toTime: '' },
    ZONE,
  );
  expect(range && range.to - range.from).toBe(25 * 3_600_000);
});

test('a time the clocks skip, an end not after the start or a missing day is no range', () => {
  expect(
    rangeOfDays(
      { fromDay: '2026-03-29', toDay: '2026-03-29', fromTime: '02:30', toTime: '' },
      ZONE,
    ),
  ).toBeNull();
  expect(
    rangeOfDays(
      { fromDay: '2026-11-10', toDay: '2026-11-10', fromTime: '12:00', toTime: '11:00' },
      ZONE,
    ),
  ).toBeNull();
  expect(
    rangeOfDays({ fromDay: '', toDay: '2026-11-10', fromTime: '', toTime: '' }, ZONE),
  ).toBeNull();
});
