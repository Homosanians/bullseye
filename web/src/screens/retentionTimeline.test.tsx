import { render, screen } from '@testing-library/react';
import { expect, test } from 'vitest';
import type { StreamEstimate } from '../api/types';
import { english } from '../i18n/generated/english';
import type { EventCost } from './settings/eventCost';
import type { GridState } from './settings/retentionGrid';
import { sharedBudgets } from './settings/retentionPreview';
import {
  calendarSpan,
  calendarTicks,
  calendarX,
  laneSegments,
  tickDate,
  warp,
} from './settings/retentionCalendar';
import { RetentionTimeline } from './settings/RetentionTimeline';
import { formatDateWords } from '../time/boxTime';
import {
  ageLimitEffect,
  cellNumbers,
  footageAges,
  formatKept,
  reallocate,
  type CellNumbers,
  type FootageAges,
  type KeptNumbers,
} from './settings/retentionNumbers';

/*
 * Look C (retention grid plan, Task 7): one number format everywhere, "now of fits", and a read-only
 * timeline back by dates: today at the right end, one lane per quality, regular and event footage in two hues in one
 * run. Solid is what is kept now, light what more fits, a mark a cap that binds.
 */

const H = 1 / 24;
/** A bar's length as its style says it: to a hundredth of a percent. */
const percent = (value: number) => `${Number(value.toFixed(2))}%`;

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
  }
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

/* ---------- The timeline back by dates ---------- */

const TODAY = Date.parse('2026-11-29T12:00:00Z');
/** A day `n` days back from today, as the timeline writes it. */
const dayBack = (n: number) => formatDateWords(TODAY - n * 86_400_000, { year: false });

/** HQ: regular 4 d now of 13 d, events 2 d now of 29 d; LQ: regular capped at 12 h, events not kept apart. */
const LANES: CellNumbers = {
  regularHigh: kept(4, 13),
  regularLow: kept(8 * H, 40, 0.5),
  eventHigh: kept(2, 29),
  eventLow: { ...kept(8 * H, 40, 0.5), state: 'sameAsRegular' },
};

test('the axis is a calendar: today at the right end, linear to 60 days, then compressed smoothly', () => {
  expect(calendarX(0, 30)).toBe(100);
  expect(calendarX(30, 30)).toBeCloseTo(0, 9);
  // Linear while the span is short: half the days, half the width.
  expect(calendarX(15, 30)).toBeCloseTo(50, 9);
  // Past 60 days the older days are pressed together, smoothly, and the last day still shows.
  expect(warp(60)).toBe(60);
  expect(warp(61) - warp(60)).toBeCloseTo(1, 1);
  expect(warp(400) - warp(399)).toBeLessThan(0.5);
  expect(calendarX(399, 400) - calendarX(400, 400)).toBeGreaterThan(0.05);
  for (let day = 1; day <= 400; day++) {
    expect(calendarX(day, 400)).toBeLessThan(calendarX(day - 1, 400));
  }
});

test('the span is the longest reach in whole days', () => {
  // The capped LQ lane reaches 12 h; HQ's events reach 29 days.
  expect(calendarSpan(LANES)).toBe(29);
  expect(calendarSpan({ ...LANES, eventHigh: kept(2, 29.3) })).toBe(30);
  // A reach under a day is still a day.
  const short: CellNumbers = {
    regularHigh: kept(0.1, 0.5),
    regularLow: kept(0.1, 0.4),
    eventHigh: { ...kept(0.1, 0.5), state: 'sameAsRegular' },
    eventLow: { ...kept(0.1, 0.4), state: 'sameAsRegular' },
  };
  expect(calendarSpan(short)).toBe(1);
});

test('ticks are dates that never collide: today and the far end always', () => {
  for (const [span, width] of [
    [40, 300],
    [400, 300],
    [3650, 300],
    [29, 1000],
  ] as const) {
    const ticks = calendarTicks(span, width);
    expect(ticks[0]).toBe(0);
    expect(ticks.at(-1)).toBe(span);
    const places = ticks.map((tick) => (calendarX(tick, span) / 100) * width);
    for (let i = 1; i < places.length; i++) {
      expect((places[i - 1] ?? 0) - (places[i] ?? 0)).toBeGreaterThanOrEqual(56);
    }
  }
  expect(tickDate(3, TODAY)).toBe(dayBack(3));
});

test('a lane is one run of colours: regular from today, then events further back; now solid, fits light', () => {
  expect(laneSegments(LANES.regularHigh, LANES.eventHigh)).toEqual([
    { kind: 'regular', shade: 'now', near: 0, far: 4 },
    { kind: 'regular', shade: 'fits', near: 4, far: 13 },
    { kind: 'events', shade: 'fits', near: 13, far: 29 },
  ]);
  // Events older than the regular footage are solid as far as they reach now.
  expect(laneSegments(kept(4, 13), kept(20, 29))).toEqual([
    { kind: 'regular', shade: 'now', near: 0, far: 4 },
    { kind: 'regular', shade: 'fits', near: 4, far: 13 },
    { kind: 'events', shade: 'now', near: 13, far: 20 },
    { kind: 'events', shade: 'fits', near: 20, far: 29 },
  ]);
});

test('events not kept apart add no colour; with regular footage not kept the lane is events alone', () => {
  expect(laneSegments(LANES.regularLow, LANES.eventLow)).toEqual([
    { kind: 'regular', shade: 'now', near: 0, far: 8 * H },
    { kind: 'regular', shade: 'fits', near: 8 * H, far: 0.5 },
  ]);
  expect(laneSegments({ ...kept(null, null), state: 'notKept' }, kept(3, 9))).toEqual([
    { kind: 'events', shade: 'now', near: 0, far: 3 },
    { kind: 'events', shade: 'fits', near: 3, far: 9 },
  ]);
});

test('each lane says its quality and its reach as dates; a binding cap says up to 12 h', () => {
  render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const notes = [...document.querySelectorAll('[data-lane-note]')].map((note) => note.textContent);
  expect(notes).toEqual([`from ${dayBack(4)}, fits back to ${dayBack(29)}`, 'up to 12 h']);
  expect(screen.getByText('HQ')).toBeInTheDocument();
  expect(screen.getByText('LQ')).toBeInTheDocument();
});

test('the text alternative says the dates of every cell', () => {
  render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const name = screen.getByRole('img').getAttribute('aria-label') ?? '';
  expect(name).toContain(`Regular, high quality: from ${dayBack(4)}, fits back to ${dayBack(13)}.`);
  expect(name).toContain('Regular, low quality: up to 12 h.');
  expect(name).toContain(`Events, high quality: from ${dayBack(2)}, fits back to ${dayBack(29)}.`);
  expect(name).toContain('Events, low quality: same as regular.');
  expect(name).not.toMatch(/≈/);
});

test('the runs are drawn where their dates are, the cap marked', () => {
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const span = calendarSpan(LANES);
  const run = (lane: string, index: number) =>
    container.querySelectorAll<HTMLElement>(`[data-lane="${lane}"] [data-run]`)[index];
  // Left edge at the far date, right edge at the near one.
  expect(run('high', 1)?.style.left).toBe(percent(calendarX(13, span)));
  expect(run('high', 1)?.style.width).toBe(percent(calendarX(4, span) - calendarX(13, span)));
  expect(run('high', 2)).toHaveAttribute('data-run', 'events-fits');
  expect(container.querySelector<HTMLElement>('[data-lane="low"] [data-cap]')?.style.left).toBe(
    percent(calendarX(0.5, span)),
  );
  // Events not kept apart: no event colour in the LQ lane.
  expect(container.querySelector('[data-lane="low"] [data-run^="events"]')).toBeNull();
});

test('Fixed days: the unmet target is a dashed mark at its date', () => {
  const short: KeptNumbers = { now: 5, fits: 20, cap: null, spaceShort: true, target: 30 };
  const numbers: CellNumbers = {
    ...LANES,
    regularHigh: short,
    eventHigh: { ...short, state: 'sameAsRegular' },
  };
  const { container } = render(<RetentionTimeline numbers={numbers} today={TODAY} />);
  expect(container.querySelector<HTMLElement>('[data-lane="high"] [data-target]')?.style.left).toBe(
    percent(calendarX(30, calendarSpan(numbers))),
  );
  expect(formatKept({ ...short, now: null })).toBe('– of 20 d, space runs out first');
  expect(formatKept(short)).toBe('5 of 20 d, space runs out first');
});

test('the legend: Regular, Events, Now, Fits, Cap', () => {
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  expect(
    [...container.querySelectorAll('[data-legend] [data-key]')].map((key) => key.textContent),
  ).toEqual(['Regular', 'Events', 'Now', 'Fits', 'Cap']);
});
