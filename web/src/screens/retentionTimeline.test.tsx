import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import { RetentionTimeline } from './settings/RetentionTimeline';
import {
  formatKept,
  spokenKept,
  timelineEnd,
  timelineX,
  type CellNumbers,
  type KeptNumbers,
} from './settings/retentionNumbers';

/*
 * Look C (retention grid plan, Task 7): one number format everywhere, "now / fits", and a read-only
 * timeline over a log time axis, one lane per quality with regular and event footage in two hues. A solid bar is what
 * is kept now, a light extension what more fits, a mark a cap that binds.
 */

const H = 1 / 24;
/** A bar's length as its style says it: to a hundredth of a percent. */
const percent = (value: number) => `${Number(value.toFixed(2))}%`;

const NUMBERS: CellNumbers = {
  regularHigh: { now: 8 * H, fits: 30, cap: 0.5 },
  regularLow: { now: 27, fits: 144, cap: null },
  eventHigh: { now: 3, fits: 60, cap: 7 },
  eventLow: { now: 27, fits: 144, cap: null, state: 'sameAsRegular' },
};

const kept = (now: number | null, fits: number | null, cap: number | null = null): KeptNumbers => ({
  now,
  fits,
  cap,
});

test('now / fits, the unit once when both share it', () => {
  expect(formatKept(kept(27, 144))).toBe('27 / 144 d');
  expect(formatKept(kept(20 * H, 6))).toBe('20 h / 6 d');
  expect(formatKept(kept(5 * H, 30 * H))).toBe('5 / 30 h');
});

test('one number once footage has reached its limit', () => {
  expect(formatKept(kept(144, 144))).toBe('144 d');
  expect(formatKept(kept(150.2, 144))).toBe('144 d');
  // Shown the same, said once: never "144 / 144 d".
  expect(formatKept(kept(143.8, 144))).toBe('144 d');
});

test('up to N when a cap binds, the age so far before it', () => {
  expect(formatKept(kept(8 * H, 30, 0.5))).toBe('8 h / up to 12 h');
  expect(formatKept(kept(0.5, 30, 0.5))).toBe('up to 12 h');
  expect(formatKept(kept(3, 60, 7))).toBe('3 d / up to 7 d');
});

test('hours under 48 h, days from 48 h', () => {
  expect(formatKept(kept(47 * H, 47 * H))).toBe('47 h');
  expect(formatKept(kept(1, 2))).toBe('24 h / 2 d');
});

test('what is not known yet, and footage not kept', () => {
  expect(formatKept(kept(null, 144))).toBe('– / 144 d');
  expect(formatKept(kept(5, null))).toBe('5 d / –');
  expect(formatKept(kept(null, null))).toBe('Not estimated yet');
  expect(formatKept({ now: 2, fits: 9, cap: null, state: 'notKept' })).toBe('Not kept');
});

test('never "≈"', () => {
  const cases = [kept(27, 144), kept(8 * H, 30, 0.5), kept(null, null), kept(0.2, 0.3)];
  for (const each of cases) {
    expect(formatKept(each)).not.toMatch(/≈|about/i);
    expect(spokenKept(each)).not.toMatch(/≈|about/i);
  }
});

test('the spoken form says each value in words', () => {
  expect(spokenKept(kept(27, 144))).toBe('27 days kept of 144 days that fit');
  expect(spokenKept(kept(144, 144))).toBe('144 days kept, all that fits');
  expect(spokenKept(kept(8 * H, 30, 0.5))).toBe('8 hours kept, up to 12 hours');
  expect(spokenKept(kept(0.5, 30, 0.5))).toBe('12 hours kept, its cap');
  expect(spokenKept({ ...kept(27, 144), state: 'sameAsRegular' })).toBe(
    'same as regular, 27 days kept of 144 days that fit',
  );
  expect(spokenKept({ ...kept(1, 2), state: 'notKept' })).toBe('not kept');
});

test('the axis is logarithmic from 0, to 150 days unless something keeps longer', () => {
  expect(timelineX(0, 150)).toBe(0);
  expect(timelineX(150, 150)).toBeCloseTo(100, 5);
  expect(timelineX(0.5, 150)).toBeGreaterThan(25);
  expect(timelineX(2, 150)).toBeLessThan(timelineX(7, 150));
  expect(timelineEnd(NUMBERS)).toBe(150);
  expect(timelineEnd({ ...NUMBERS, regularLow: kept(27, 400) })).toBe(730);
});

test('the timeline is one image whose text lists each value', () => {
  render(<RetentionTimeline numbers={NUMBERS} />);
  const image = screen.getByRole('img', { name: /^Kept footage over time/ });
  const name = image.getAttribute('aria-label') ?? '';
  expect(name).toContain('Regular, high quality: 8 hours kept, up to 12 hours.');
  expect(name).toContain('Regular, low quality: 27 days kept of 144 days that fit.');
  expect(name).toContain('Events, high quality: 3 days kept, up to 7 days.');
  expect(name).toContain(
    'Events, low quality: same as regular, 27 days kept of 144 days that fit.',
  );
  expect(name).not.toMatch(/≈/);
});

test('the axis ticks and the legend', () => {
  const { container } = render(<RetentionTimeline numbers={NUMBERS} />);
  const ticks = [...container.querySelectorAll('[data-tick]')].map((tick) => tick.textContent);
  expect(ticks).toEqual(['0', '12 h', '2 d', '7 d', '30 d', '150 d']);
  const legend = container.querySelector('[data-legend]')?.textContent ?? '';
  for (const word of ['Regular', 'Events', 'Kept now', 'More fits', 'Cap']) {
    expect(legend).toContain(word);
  }
});

test('the bars are as long as the numbers, on the log axis', () => {
  const { container } = render(<RetentionTimeline numbers={NUMBERS} />);
  const bar = (name: string) => container.querySelector<HTMLElement>(`[data-bar="${name}"]`);
  const pct = (days: number) => percent(timelineX(days, 150));

  // Regular low quality: 27 days now, more fits up to 144 days, no cap.
  expect(bar('regularLow-now')?.style.width).toBe(pct(27));
  expect(bar('regularLow-more')?.style.left).toBe(pct(27));
  expect(bar('regularLow-more')?.style.width).toBe(
    percent(timelineX(144, 150) - timelineX(27, 150)),
  );
  expect(bar('regularLow-cap')).toBeNull();

  // Regular high quality: 8 h now, up to its 12 h cap, marked there.
  expect(bar('regularHigh-now')?.style.width).toBe(pct(8 * H));
  expect(bar('regularHigh-more')?.style.width).toBe(
    percent(timelineX(0.5, 150) - timelineX(8 * H, 150)),
  );
  expect(bar('regularHigh-cap')?.style.left).toBe(pct(0.5));

  // Events high quality: its own hue, its cap at 7 days.
  expect(bar('eventHigh-now')?.style.width).toBe(pct(3));
  expect(bar('eventHigh-cap')?.style.left).toBe(pct(7));
  expect(bar('eventHigh-now')?.closest('[data-kind]')).toHaveAttribute('data-kind', 'events');
  expect(bar('regularHigh-now')?.closest('[data-kind]')).toHaveAttribute('data-kind', 'regular');
});

test('footage at its limit is one solid bar with no extension', () => {
  const full: CellNumbers = { ...NUMBERS, regularLow: kept(144, 144) };
  const { container } = render(<RetentionTimeline numbers={full} />);
  expect(container.querySelector<HTMLElement>('[data-bar="regularLow-now"]')?.style.width).toBe(
    percent(timelineX(144, 150)),
  );
  expect(container.querySelector('[data-bar="regularLow-more"]')).toBeNull();
});

test('regular footage not kept draws no regular bars and says so', () => {
  const eventsOnly: CellNumbers = {
    ...NUMBERS,
    regularHigh: { ...kept(null, null), state: 'notKept' },
    regularLow: { ...kept(null, null), state: 'notKept' },
  };
  const { container } = render(<RetentionTimeline numbers={eventsOnly} />);
  expect(container.querySelector('[data-bar^="regularHigh"]')).toBeNull();
  expect(screen.getByRole('img').getAttribute('aria-label')).toContain(
    'Regular, high quality: not kept.',
  );
});
