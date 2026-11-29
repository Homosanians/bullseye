import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { StreamEstimate } from '../api/types';
import { english } from '../i18n/generated/english';
import type { EventCost } from './settings/eventCost';
import type { GridState } from './settings/retentionGrid';
import { sharedBudgets } from './settings/retentionPreview';
import { RetentionTimeline } from './settings/RetentionTimeline';
import {
  ageLimitEffect,
  cellNumbers,
  footageAges,
  formatKept,
  reallocate,
  spokenKept,
  tickLabel,
  timelineEnd,
  timelineX,
  visibleTicks,
  type CellNumbers,
  type FootageAges,
  type KeptNumbers,
} from './settings/retentionNumbers';

/*
 * Look C (retention grid plan, Task 7): one number format everywhere, "now of fits", and a read-only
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

test('now of fits, the unit once when both share it', () => {
  expect(formatKept(kept(27, 144))).toBe('27 of 144 d');
  expect(formatKept(kept(20 * H, 6))).toBe('20 h of 6 d');
  expect(formatKept(kept(5 * H, 30 * H))).toBe('5 of 30 h');
});

test('one number once footage has reached its limit', () => {
  expect(formatKept(kept(144, 144))).toBe('144 d');
  expect(formatKept(kept(150.2, 144))).toBe('144 d');
  // Shown the same, said once: never "144 of 144 d".
  expect(formatKept(kept(143.8, 144))).toBe('144 d');
});

test('up to N when a cap binds, the age so far before it', () => {
  expect(formatKept(kept(8 * H, 30, 0.5))).toBe('8 h of up to 12 h');
  expect(formatKept(kept(0.5, 30, 0.5))).toBe('up to 12 h');
  expect(formatKept(kept(3, 60, 7))).toBe('3 d of up to 7 d');
});

test('hours under 48 h, days from 48 h', () => {
  expect(formatKept(kept(47 * H, 47 * H))).toBe('47 h');
  expect(formatKept(kept(1, 2))).toBe('24 h of 2 d');
});

test('what is not known yet, and footage not kept', () => {
  expect(formatKept(kept(null, 144))).toBe('– of 144 d');
  expect(formatKept(kept(5, null))).toBe('5 d of –');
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
  // Two kinds, one split key for the two shades, and the cap: no grey keys of their own.
  for (const word of ['Regular', 'Events', 'Now / fits', 'Cap']) {
    expect(legend).toContain(word);
  }
  expect(legend).not.toMatch(/Kept now|More fits/);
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

/* ---------- PR 533 review ---------- */

const AGES: FootageAges = {
  regular: { high: 2, low: 2 },
  events: { high: 1, low: 1 },
};
const SPACE: GridState = {
  strategy: 'space',
  regularKept: true,
  cells: {
    regularHigh: { kind: 'space' },
    regularLow: { kind: 'space' },
    eventHigh: { kind: 'upTo', hours: 168 },
    eventLow: { kind: 'space' },
  },
};
const COST: EventCost = {
  mode: 'share',
  main: { regular: 30, regularOff: 32, events: 20 },
  sub: { regular: 40, regularOff: 42, events: 50 },
};

test('an event cap that does not bind leaves events as long as their regular footage (the longer-of rule)', () => {
  // Regular HQ about 30 d, Events HQ Up to 7 d, its share about 20 d: events live 30 d, the longer-of rule.
  const numbers = cellNumbers(SPACE, COST, AGES, null);
  expect(numbers.eventHigh.cap).toBeNull();
  expect(numbers.eventHigh.fits).toBe(30);
});

test('an event cap that binds holds events past their regular footage to the cap', () => {
  const short: EventCost = { ...COST, main: { regular: 2, regularOff: 3, events: 20 } };
  expect(cellNumbers(SPACE, short, AGES, null).eventHigh.cap).toBe(7);
});

function stream(cameraId: string, role: 'main' | 'sub', budget: number): StreamEstimate {
  return {
    cameraId,
    stream: role,
    budgetBytes: budget,
    usedBytes: budget,
    bytesPerDay: role === 'main' ? 10 : 2,
    estimatedDays: null,
    oldest: null,
    settled: false,
  };
}

test('the footage of a deleted camera takes no share when the split is moved', () => {
  const streams = [
    stream('gate', 'main', 300),
    stream('gate', 'sub', 100),
    stream('gone', 'main', 300),
    stream('gone', 'sub', 100),
  ];
  const options = {
    share: 30,
    sharing: 'equal_time' as const,
    split: 'time' as const,
    leaveOut: new Set(['gone']),
  };
  const moved = reallocate(streams, options);
  const gate = moved.filter((each) => each.cameraId === 'gate');
  // Gate's space is the live cameras' pool: its own 400, nothing of the deleted camera's.
  expect(gate.reduce((sum, each) => sum + each.budgetBytes, 0)).toBeCloseTo(400, 5);
  // The deleted camera keeps what it reports.
  expect(moved.filter((each) => each.cameraId === 'gone').map((each) => each.budgetBytes)).toEqual([
    300, 100,
  ]);
  // One helper (`sharedBudgets`): the budgets are those the deleted camera has no part in.
  expect(sharedBudgets(streams, options).budgets.has('gone')).toBe(false);
});

test('regular "now" is never the event age: unknown while events are the oldest footage, unless at the limit', () => {
  const at = Date.parse('2026-11-29T12:00:00Z');
  const ago = (days: number) => new Date(at - days * 86_400_000).toISOString();
  const streams: StreamEstimate[] = [
    { ...stream('gate', 'main', 300), oldest: ago(9), eventOldest: ago(9) },
    { ...stream('gate', 'sub', 100), oldest: ago(5), eventOldest: ago(3) },
  ];
  const ages = footageAges(streams, at);
  const numbers = cellNumbers(SPACE, COST, ages, null);
  // High quality: its oldest footage is an event, 9 days old, while 30 d fit: the regular age is not known.
  expect(numbers.regularHigh.now).toBeNull();
  // Low quality: its oldest footage is regular.
  expect(numbers.regularLow.now).toBeCloseTo(5, 5);
  // At the limit the oldest footage is as old as what fits, whatever it is.
  const full = cellNumbers(
    SPACE,
    { ...COST, main: { regular: 9, regularOff: 9, events: 9 } },
    ages,
    null,
  );
  expect(full.regularHigh.now).toBeCloseTo(9, 5);
});

test('under Fixed days a row whose space runs out before its days says so', () => {
  const days: GridState = {
    strategy: 'days',
    regularKept: true,
    cells: {
      regularHigh: { kind: 'upTo', hours: 720 },
      regularLow: { kind: 'upTo', hours: 720 },
      eventHigh: { kind: 'apart' },
      eventLow: { kind: 'apart' },
    },
  };
  const numbers = cellNumbers(
    days,
    {
      mode: 'off',
      main: { regular: 20, regularOff: 20, events: 20 },
      sub: { regular: 30, regularOff: 30, events: 30 },
    },
    { regular: { high: 5, low: 5 }, events: { high: null, low: null } },
    null,
  );
  expect(formatKept(numbers.regularHigh)).toBe('5 of 20 d, space runs out first');
  expect(formatKept(numbers.regularLow)).toBe('5 d of up to 30 d');
  expect(formatKept({ now: 5, fits: 20, cap: null, spaceShort: true })).toBe(
    '5 of 20 d, space runs out first',
  );
});

test('long ticks read in years, and a narrow axis drops ticks so no labels collide', () => {
  expect(tickLabel(365)).toBe('1 y');
  expect(tickLabel(1825)).toBe('5 y');
  expect(tickLabel(3650)).toBe('10 y');
  const width = 300;
  const shown = visibleTicks(3650, width);
  expect(shown[0]).toBe(0);
  expect(shown.at(-1)).toBe(3650);
  const places = shown.map((tick) => (timelineX(tick, 3650) / 100) * width);
  for (let i = 1; i < places.length; i++) {
    expect((places[i] ?? 0) - (places[i - 1] ?? 0)).toBeGreaterThanOrEqual(36);
  }
  // A wide axis keeps every tick.
  expect(visibleTicks(150, 1000)).toEqual([0, 0.5, 2, 7, 30, 150]);
});

test('the legend and the measuring line are outside the image; the measuring line is announced politely', () => {
  const none: KeptNumbers = { now: null, fits: null, cap: null };
  const { container } = render(
    <RetentionTimeline
      numbers={{ regularHigh: none, regularLow: none, eventHigh: none, eventLow: none }}
    />,
  );
  const image = screen.getByRole('img');
  expect(image.querySelector('[data-legend]')).toBeNull();
  expect(container.querySelector('[data-legend]')).not.toBeNull();
  const measuring = screen.getByText(/^Not estimated yet/);
  expect(image.contains(measuring)).toBe(false);
  expect(measuring.closest('[aria-live="polite"]')).not.toBeNull();
});

test('no string of the app says "≈"', () => {
  expect(JSON.stringify(english.core)).not.toMatch(/≈/);
});

/* ---------- Gate 4 reviews of PR 533 ---------- */

test('the age limit decides with the one format: a room shown as the limit is not cut by it', () => {
  // 7.4 d is shown "7 d": "Room for 7 d, capped at 7 d" would contradict itself.
  expect(ageLimitEffect(7.4, 7)).toEqual({ days: 7.4, capped: false });
  expect(ageLimitEffect(7.6, 7)).toEqual({ days: 7.6, capped: true });
  // Under 48 h the one format is hours: 1.4 d is 34 h, past a 1 d limit.
  expect(ageLimitEffect(1.4, 1)).toEqual({ days: 1.4, capped: true });
  expect(ageLimitEffect(12, 4000)).toBeNull();
});

test('a capped regular cell keeps its room as what fits, and the age limit bounds that room', () => {
  const capped: GridState = {
    ...SPACE,
    cells: { ...SPACE.cells, regularHigh: { kind: 'upTo', hours: 12 } },
  };
  const room: EventCost = { ...COST, main: { regular: 4, regularOff: 4, events: 4 } };
  expect(cellNumbers(capped, room, AGES, null).regularHigh).toMatchObject({ fits: 4, cap: 0.5 });
  expect(cellNumbers(capped, room, AGES, 3).regularHigh).toMatchObject({ fits: 3, cap: 0.5 });
});
