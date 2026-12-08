import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { readFileSync } from 'node:fs';
import { expect, test } from 'vitest';
import type { StorageHealth, StreamEstimate } from '../api/types';
import { english } from '../i18n/generated/english';
import type { EventCost } from './settings/eventCost';
import type { GridState } from './settings/retentionGrid';
import { sharedBudgets } from './settings/retentionPreview';
import {
  calendarSpan,
  calendarTicks,
  calendarX,
  dateBack,
  datedReach,
  labelWidth,
  laneNote,
  laneRange,
  laneSegments,
  laneTips,
  rangePart,
  warp,
  type Axis,
  type Tick,
} from './settings/retentionCalendar';
import { placeRuns, tipPlace } from './settings/RetentionTimeline';
import { ChartTooltip } from '../components/ChartTooltip';
import { RetentionTimeline } from './settings/RetentionTimeline';
import { formatDateWords } from '../time/boxTime';
import {
  ageLimitEffect,
  ageLimitLine,
  ageLimitRoom,
  cameraNumbers,
  cellNumbers,
  footageAges,
  formatKept,
  reallocate,
  type CellNumbers,
  type FootageAges,
  type KeptNumbers,
} from './settings/retentionNumbers';

/*
 * Look C: one number format everywhere, "now of fits", and a read-only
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
  expect(ageLimitEffect(7.4, 7)).toEqual({ days: 7.4, capped: false, same: true });
  expect(ageLimitEffect(7.6, 7)).toEqual({ days: 7.6, capped: true, same: false });
  // Under 48 h the one format is hours: 1.4 d is 34 h, past a 1 d limit.
  expect(ageLimitEffect(1.4, 1)).toEqual({ days: 1.4, capped: true, same: false });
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

test('the text alternative says the dates of every cell', () => {
  render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const name = screen.getByRole('img').getAttribute('aria-label') ?? '';
  expect(name).toContain(
    `Continuous, high quality: from ${dayBack(4)}, fits back to ${dayBack(13)}.`,
  );
  expect(name).toContain('Continuous, low quality: up to 12 h.');
  expect(name).toContain(`Events, high quality: from ${dayBack(2)}, fits back to ${dayBack(29)}.`);
  expect(name).toContain('Events, low quality: same as continuous.');
  expect(name).not.toMatch(/≈/);
});

test('the runs are drawn where their dates are, the cap marked', () => {
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const span = calendarSpan(LANES);
  const run = (lane: string, index: number) =>
    container.querySelectorAll<HTMLElement>(`[data-lane="${lane}"] [data-run]`)[index];
  // Right edge at the near date (anchored there), as wide as back to the far one.
  expect(run('high', 1)?.style.right).toBe(percent(100 - calendarX(4, span)));
  expect(run('high', 1)?.style.width).toBe(percent(calendarX(4, span) - calendarX(13, span)));
  expect(run('high', 2)).toHaveAttribute('data-run', 'events-fits');
  // The capped run carries its cap mark beside it.
  expect(container.querySelector('[data-lane="low"] [data-run][data-capped]')).not.toBeNull();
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
  // Inset from the axis's edge, so a target at the far end still shows.
  expect(container.querySelector<HTMLElement>('[data-lane="high"] [data-target]')?.style.left).toBe(
    percent(Math.max(1, calendarX(30, calendarSpan(numbers)))),
  );
  expect(formatKept({ ...short, now: null })).toBe('– of 20 d, space runs out first');
  expect(formatKept(short)).toBe('5 of 20 d, space runs out first');
});

/* ---------- Final reviews of PR 533 ---------- */

const UTC = 'UTC';
test('one sentence pattern, no "full": back to a date, the reason under Fixed days', () => {
  expect(datedReach(kept(13, 13), TODAY)).toBe(`back to ${dayBack(13)}`);
  const short: KeptNumbers = { now: 5, fits: 5, cap: null, spaceShort: true, target: 30 };
  expect(datedReach(short, TODAY)).toBe(`back to ${dayBack(5)}, space runs out first`);
  expect(datedReach({ ...short, now: 4 }, TODAY)).toBe(
    `from ${dayBack(4)}, fits back to ${dayBack(5)}, space runs out first`,
  );
});

test('the rows and the lanes round alike: "12 of 29 d" reads from the date 12 days back', () => {
  expect(formatKept(kept(12.4, 29))).toBe('12 of 29 d');
  expect(datedReach(kept(12.4, 29), TODAY)).toBe(
    `from ${dayBack(12)}, fits back to ${dayBack(29)}`,
  );
});

test('the age-limit line: the same as the limit, capped, less, in days and in hours', () => {
  expect(ageLimitLine(7.4, 7)).toBe('Room for 7 d, the same as the limit');
  expect(ageLimitLine(12, 7)).toBe('Room for 12 d, capped at 7 d');
  expect(ageLimitLine(5, 7)).toBe('Room for 5 d, less than the limit');
  expect(ageLimitLine(1.4, 1)).toBe('Room for 34 h, capped at 1 d');
  expect(ageLimitLine(1, 1)).toBe('Room for 24 h, the same as the limit');
  expect(ageLimitLine(0.9, 1)).toBe('Room for 22 h, less than the limit');
  expect(ageLimitLine(null, 7)).toBeNull();
});

test('the age-limit room: low quality, else high quality (no sub stream), else events (Events only)', () => {
  const none: KeptNumbers = { now: null, fits: null, cap: null };
  const notKept: KeptNumbers = { ...none, state: 'notKept' };
  expect(
    ageLimitRoom({
      regularHigh: kept(1, 4),
      regularLow: kept(1, 13),
      eventHigh: none,
      eventLow: none,
    }),
  ).toBe(13);
  expect(
    ageLimitRoom({ regularHigh: kept(1, 4), regularLow: none, eventHigh: none, eventLow: none }),
  ).toBe(4);
  expect(
    ageLimitRoom({
      regularHigh: notKept,
      regularLow: notKept,
      eventHigh: kept(1, 9),
      eventLow: kept(1, 29),
    }),
  ).toBe(29);
});

test('events and regular footage both at the age limit: the event row says up to 7 d too', () => {
  const room: EventCost = {
    mode: 'share',
    main: { regular: 7, regularOff: 7, events: 20 },
    sub: { regular: 7, regularOff: 7, events: 20 },
  };
  const grid: GridState = { ...SPACE, cells: { ...SPACE.cells, eventHigh: { kind: 'space' } } };
  const numbers = cellNumbers(grid, room, AGES, 7);
  expect(numbers.regularHigh.cap).toBe(7);
  expect(numbers.eventHigh.cap).toBe(7);
  expect(formatKept({ ...numbers.eventHigh, now: 7 })).toBe('up to 7 d');
});

test('past 60 days the compressed part of the axis is marked; within 60 days it is not', () => {
  const long: CellNumbers = { ...LANES, eventHigh: kept(2, 200) };
  const { container, unmount } = render(<RetentionTimeline numbers={long} today={TODAY} />);
  expect(container.querySelector<HTMLElement>('[data-compressed]')?.style.width).toBe(
    percent(calendarX(60, 200)),
  );
  unmount();
  const short = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  expect(short.container.querySelector('[data-compressed]')).toBeNull();
});

/* ---------- Round 3 of PR 533 ---------- */

/** A tick's label extent in pixels, as it is anchored. */
function extent(tick: Tick, span: number, width: number): [number, number] {
  const x = (calendarX(tick.daysAgo, span) / 100) * width;
  const w = labelWidth(tick.label);
  if (tick.anchor === 'end') return [x - w, x];
  if (tick.anchor === 'start') return [x, x + w];
  return [x - w / 2, x + w / 2];
}
/** The labels drawn: today's, the steps' that are not quiet, the far end's. */
const labels = (axis: Axis) =>
  [axis.today, ...axis.steps.filter((tick) => tick.quiet !== true), axis.far].filter(
    (tick): tick is Tick => tick !== null,
  );
function noCollisions(axis: Axis, span: number, width: number) {
  const spans = labels(axis)
    .map((tick) => extent(tick, span, width))
    .toSorted((a, b) => a[0] - b[0]);
  for (let i = 1; i < spans.length; i++) {
    expect((spans[i]?.[0] ?? 0) - (spans[i - 1]?.[1] ?? 0)).toBeGreaterThanOrEqual(8);
  }
}
const at = Date.parse('2026-11-29T12:00:00Z');
const day = (iso: string) => formatDateWords(Date.parse(iso), { timeZone: UTC, year: false });

test('every calendar step of the chosen size is kept: no Monday lost to the end labels', () => {
  // camera-1440: about 29 days on a 650 px axis; same-as-regular: about 14 days.
  const month = calendarTicks(29.3, 650, at, UTC);
  expect(month.steps.map((tick) => tick.label)).toEqual(
    ['2026-11-23', '2026-11-16', '2026-11-09', '2026-11-02'].map((iso) => day(`${iso}T12:00:00Z`)),
  );
  noCollisions(month, 29.3, 650);
  const fortnight = calendarTicks(14.2, 650, at, UTC);
  expect(fortnight.steps.map((tick) => tick.label)).toContain(day('2026-11-23T12:00:00Z'));
  expect(fortnight.steps.map((tick) => tick.label)).toContain(day('2026-11-16T12:00:00Z'));
  noCollisions(fortnight, 14.2, 650);
});

test("today is always labelled: a step it would touch keeps its gridline, its label gives way; so does the far end's", () => {
  // A Tuesday: Monday's step is a day back, too close on a 230 px axis for both labels.
  const tuesday = Date.parse('2026-12-01T12:00:00Z');
  const axis = calendarTicks(29, 230, tuesday, UTC);
  expect(axis.today?.label).toBe(day('2026-12-01T12:00:00Z'));
  const monday = axis.steps.find((tick) => tick.label === day('2026-11-30T12:00:00Z'));
  expect(monday?.quiet).toBe(true);
  expect(axis.gridlines).toContain(monday?.daysAgo);
  noCollisions(axis, 29, 230);
  expect(axis.gridlines).toContain(29);
  expect(axis.gridlines).toContain(0);
});

test('past 60 days one step size across the axis, month starts or coarser; the far end gives way to a step', () => {
  // long-span: 290 days on a 230 px axis.
  const axis = calendarTicks(290, 230, at, UTC);
  noCollisions(axis, 290, 230);
  const dates = axis.steps.map((tick) => new Date(at - tick.daysAgo * 86_400_000));
  expect(dates.length).toBeGreaterThan(0);
  for (const date of dates) expect(date.getUTCDate()).toBe(1);
  // One size: the months between neighbouring steps are all the same.
  const months = dates.map((date) => date.getUTCFullYear() * 12 + date.getUTCMonth());
  const strides = new Set(months.slice(1).map((month, i) => (months[i] ?? 0) - month));
  expect(strides.size).toBeLessThanOrEqual(1);
});

test('the year is said once, on the first tick of the new year', () => {
  // january-390: 29 days back from 12 Jan 2027 on a 230 px axis.
  const january = Date.parse('2027-01-12T12:00:00Z');
  const axis = calendarTicks(29, 230, january, UTC);
  noCollisions(axis, 29, 230);
  const withYear = labels(axis).filter((tick) => /20\d\d/.test(tick.label));
  expect(withYear).toHaveLength(1);
  expect(withYear[0]?.label).toMatch(/2027/);
  expect(new Date(january - (withYear[0]?.daysAgo ?? 0) * 86_400_000).getUTCFullYear()).toBe(2027);
});

test('days are counted on the calendar in the zone, across a clock change', () => {
  // Berlin moved its clocks forward on 29 Mar 2026: that day had 23 hours. 00:30 on 30 Mar there.
  const when = Date.parse('2026-03-29T22:30:00Z');
  const axis = calendarTicks(5, null, when, 'Europe/Berlin');
  const berlin = (iso: string) =>
    formatDateWords(Date.parse(iso), { timeZone: 'Europe/Berlin', year: false });
  expect(axis.today?.label).toBe(berlin('2026-03-30T10:00:00Z'));
  const the29th = axis.steps.find((tick) => tick.label === berlin('2026-03-29T10:00:00Z'));
  expect(the29th?.daysAgo).toBeCloseTo(23.5 / 24, 6);
  expect(axis.steps.map((tick) => tick.label)).toContain(berlin('2026-03-28T10:00:00Z'));
});

test('the axis ends at the longest reach, not a whole day past it, and holds the longest camera', () => {
  expect(calendarSpan(LANES)).toBeCloseTo(29, 9);
  expect(calendarSpan({ ...LANES, eventHigh: kept(2, 29.3) })).toBeCloseTo(29.3, 9);
  expect(calendarSpan(LANES, { high: { min: 1, max: 45 }, low: null })).toBeCloseTo(45, 9);
});

test('a lane says one date: the oldest footage you can go back to now; a capped lane "last 12 h"', () => {
  // The farther of its kinds now: regular 12 d, events 12 d.
  expect(laneNote(kept(12, 13), kept(12, 29), TODAY)).toBe(`since ${dayBack(12)}`);
  expect(laneNote(kept(4, 13), kept(9, 29), TODAY)).toBe(`since ${dayBack(9)}`);
  expect(laneNote(kept(8 * H, 40, 0.5), kept(0.5, 9), TODAY)).toBe('last 12 h');
  expect(laneNote({ ...kept(null, null), state: 'notKept' }, kept(3, 9), TODAY)).toBe(
    `since ${dayBack(3)}`,
  );
  // No numbers in the lane: they are the rows'.
  expect(laneNote(kept(2, 4), kept(3, 20, 7), TODAY)).not.toMatch(/of|Regular|events|fits/);
});

test('on the global page a lane with cameras that differ says their range alone', () => {
  expect(rangePart({ min: 0.5, max: 4 })).toBe('12 h to 4 d');
  expect(rangePart({ min: 4, max: 4.2 })).toBeNull();
  const { container } = render(
    <RetentionTimeline
      numbers={LANES}
      today={TODAY}
      ranges={{ high: { min: 0.5, max: 29 }, low: { min: 0.5, max: 0.5 } }}
    />,
  );
  expect(container.querySelector('[data-lane-row="high"] [data-lane-note]')?.textContent).toBe(
    '12 h to 29 d',
  );
  // The shortest camera's line only where the cameras differ, at least 12 px.
  expect(container.querySelector('[data-lane="high"] [data-guaranteed]')).toHaveAttribute(
    'data-min-px',
    '12',
  );
  expect(container.querySelector('[data-lane="low"] [data-guaranteed]')).toBeNull();
});

test('a missing stream is neither drawn nor counted', () => {
  const ages: FootageAges = {
    regular: { high: 2, low: null },
    events: { high: 1, low: null },
    present: { high: true, low: false },
  };
  const capped: GridState = {
    ...SPACE,
    cells: { ...SPACE.cells, regularLow: { kind: 'upTo', hours: 12 } },
  };
  const numbers = cellNumbers(capped, { ...COST, sub: null }, ages, null);
  expect(numbers.regularLow.state).toBe('noStream');
  expect(numbers.eventLow.state).toBe('noStream');
  expect(laneRange([numbers], 'low')).toBeNull();
  expect(calendarSpan({ ...numbers, regularHigh: kept(1, 3), eventHigh: kept(1, 3) })).toBeCloseTo(
    3,
    9,
  );
  const { container } = render(<RetentionTimeline numbers={numbers} today={TODAY} />);
  expect(container.querySelector('[data-lane="low"] [data-run]')).toBeNull();
  expect(container.querySelector('[data-lane-row="low"] [data-lane-note]')?.textContent).toBe(
    'No stream',
  );
});

test("one helper works out a camera's numbers: settled streams and unreadable settings alike", () => {
  const storage: StorageHealth = {
    limitBytes: 1000,
    usedBytes: 0,
    filesystemBytes: 2000,
    reachDays: null,
    totalDays: 30,
    limitedByFreeSpace: false,
    strategy: 'space' as const,
    streams: [
      { ...stream('gate', 'main', 300), oldest: new Date(at - 2 * 86_400_000).toISOString() },
      { ...stream('yard', 'main', 300), settled: true },
    ],
    deletedCameras: [],
  };
  const read = () => null;
  const gate = cameraNumbers({ id: 'gate', read, storage, streams: storage.streams, today: at });
  expect(gate?.regularHigh.now).toBeCloseTo(2, 6);
  expect(gate?.regularLow.state).toBe('noStream');
  // A camera that records nothing has no numbers.
  expect(
    cameraNumbers({ id: 'yard', read, storage, streams: storage.streams, today: at }),
  ).toBeNull();
});

test('the legend is three short keys at most, the marks one word each and only when drawn', () => {
  const { container, unmount } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const keys = () =>
    [...container.querySelectorAll('[data-legend] [data-key]')].map((key) => key.textContent);
  expect(keys()).toEqual(['Continuous', 'Events', 'Faint: room left', 'Cap']);
  unmount();
  const faintOnly: CellNumbers = {
    regularHigh: kept(null, 13),
    regularLow: kept(null, 20),
    eventHigh: { ...kept(null, 13), state: 'sameAsRegular' },
    eventLow: { ...kept(null, 20), state: 'sameAsRegular' },
  };
  const again = render(<RetentionTimeline numbers={faintOnly} today={TODAY} />);
  expect(
    [...again.container.querySelectorAll('[data-legend] [data-key]')].map((key) => key.textContent),
  ).toEqual(['Continuous']);
});

test('a capped run is readable, its cap at its true end, and nothing is drawn over it', () => {
  // 12 h on a 290-day axis 230 px wide, events beyond it from the same point.
  const placed = placeRuns(laneSegments(kept(0.5, 40, 0.5), kept(0.5, 290)), 290, 230);
  const regular = placed.filter((run) => run.kind === 'regular');
  const events = placed.filter((run) => run.kind === 'events');
  const pxOf = (pct: number) => (pct / 100) * 230;
  expect(pxOf(regular.reduce((sum, run) => sum + run.width, 0))).toBeGreaterThanOrEqual(14 - 1e-6);
  const regularLeft = Math.min(...regular.map((run) => run.right - run.width));
  for (const run of events) expect(run.right).toBeLessThanOrEqual(regularLeft + 1e-9);
  // No sliver: a run with no width of its own is not drawn.
  expect(placed.every((run) => pxOf(run.width) >= 1)).toBe(true);
});

test("Fixed days: a dashed track from the bar's end to the target, labelled with its days", () => {
  const short: KeptNumbers = { now: 5, fits: 20, cap: null, spaceShort: true, target: 30 };
  const numbers: CellNumbers = {
    ...LANES,
    regularHigh: short,
    eventHigh: { ...short, state: 'sameAsRegular' },
  };
  const { container } = render(<RetentionTimeline numbers={numbers} today={TODAY} />);
  const span = calendarSpan(numbers);
  const track = container.querySelector<HTMLElement>('[data-lane="high"] [data-shortfall]');
  expect(track?.style.left).toBe(percent(calendarX(30, span)));
  expect(track?.style.width).toBe(percent(calendarX(20, span) - calendarX(30, span)));
  expect(container.querySelector('[data-lane="high"] [data-target]')?.textContent).toBe(
    '30 days set',
  );
  // Its own mark in the legend, apart from the compressed part's.
  expect(container.querySelector('[data-legend] [data-key="target"]')?.textContent).toBe('Set');
});

test('the lanes are named as the rows: High quality, Low quality', () => {
  render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  expect(screen.getByText('High quality')).toBeInTheDocument();
  expect(screen.getByText('Low quality')).toBeInTheDocument();
});

/* ---------- Round 4 of PR 533 ---------- */

test('before the streams are read no stream is missing: the timeline waits, it never says "No stream"', () => {
  const ages = footageAges([], at);
  expect(ages.present).toBeUndefined();
  const numbers = cellNumbers(SPACE, null, ages, null);
  expect(numbers.regularLow.state).toBeUndefined();
  expect(numbers.regularHigh.state).toBeUndefined();
  // Read, with a main stream only: then the sub stream is missing.
  const read = footageAges([stream('gate', 'main', 300)], at);
  expect(read.present).toEqual({ high: true, low: false });
});

/** The ticks drawn: today's, the steps that are not quiet, the far end's, each within the axis. */
function drawnWithin(axis: Axis, span: number, width: number) {
  for (const tick of labels(axis)) {
    const [a, b] = extent(tick, span, width);
    expect(a).toBeGreaterThanOrEqual(-0.5);
    expect(b).toBeLessThanOrEqual(width + 0.5);
  }
}

test('labels never collide and never spill past the axis, from 10 days to 10 years, at every width', () => {
  const todays = [
    Date.parse('2027-01-10T12:00:00Z'),
    Date.parse('2026-11-29T12:00:00Z'),
    Date.parse('2026-03-29T22:30:00Z'),
  ];
  const cases: [number, number][] = [
    [10, 300],
    [40, 300],
    [200, 300],
    [1200, 300],
    [40, 1000],
    [400, 640],
    [3650, 300],
    [3650, 390],
    [3650, 768],
    [3650, 1440],
  ];
  for (const when of todays) {
    for (const zone of [UTC, 'Europe/Berlin']) {
      for (const [span, width] of cases) {
        const axis = calendarTicks(span, width, when, zone);
        noCollisions(axis, span, width);
        drawnWithin(axis, span, width);
        expect(axis.today).not.toBeNull();
      }
    }
  }
});

test('the step sizes: days, Mondays, month starts, years', () => {
  const days = calendarTicks(10, null, at, UTC).steps;
  expect(days.map((tick) => tick.label)).toEqual(
    [1, 2, 3, 4, 5, 6, 7, 8, 9].map((n) =>
      day(new Date(Date.parse('2026-11-29T12:00:00Z') - n * 86_400_000).toISOString()),
    ),
  );
  const weeks = calendarTicks(40, null, at, UTC).steps;
  expect(
    new Set(weeks.map((tick) => new Date(at - tick.daysAgo * 86_400_000).getUTCDay())),
  ).toEqual(new Set([1]));
  const months = calendarTicks(200, null, at, UTC).steps;
  expect(months.every((tick) => new Date(at - tick.daysAgo * 86_400_000).getUTCDate() === 1)).toBe(
    true,
  );
  const years = calendarTicks(1200, null, at, UTC).steps;
  expect(years.map((tick) => tick.label)).toEqual(['2026', '2025', '2024']);
});

test('dates are written in one style: no zero-padded day, the year only where it changes', () => {
  const january = Date.parse('2027-01-12T12:00:00Z');
  for (const width of [230, 390, 640]) {
    const axis = calendarTicks(29, width, january, UTC);
    for (const tick of labels(axis)) expect(tick.label).not.toMatch(/\b0\d\b/);
  }
  expect(dateBack(40, january, UTC)).not.toMatch(/\b0\d\b/);
});

test("the far end never repeats today's date: under a day back it carries its year", () => {
  const axis = calendarTicks(0.3, 300, at, UTC);
  if (axis.far !== null) expect(axis.far.label).not.toBe(axis.today?.label);
});

test('labels stay unique across a clock change', () => {
  const when = Date.parse('2026-03-29T22:30:00Z');
  for (const span of [5, 9]) {
    const axis = calendarTicks(span, null, when, 'Europe/Berlin');
    const words = labels(axis).map((tick) => tick.label);
    expect(new Set(words).size).toBe(words.length);
  }
});

test("the shortest camera's line runs from today back to the shortest camera's reach", () => {
  const { container } = render(
    <RetentionTimeline
      numbers={LANES}
      today={TODAY}
      ranges={{ high: { min: 2, max: 29 }, low: null }}
    />,
  );
  const span = calendarSpan(LANES, { high: { min: 2, max: 29 }, low: null });
  const line = container.querySelector<HTMLElement>('[data-lane="high"] [data-guaranteed]');
  expect(line?.style.right).toBe(percent(0));
  expect(line?.style.width).toBe(percent(100 - calendarX(2, span)));
});

test("each kind's legend swatch pairs its solid and its faint shade", () => {
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  for (const kind of ['regular', 'events']) {
    const shades = [
      ...container.querySelectorAll(`[data-legend] [data-key="${kind}"] [data-shade]`),
    ].map((shade) => shade.getAttribute('data-shade'));
    expect(shades).toEqual(['now', 'fits']);
  }
});

test("a lane's date stops where its row's number does: footage older than what fits is not counted", () => {
  // The row says "5 d" (full), so the lane says 5 days back, not the 12 days of older footage still there.
  expect(laneNote(kept(12, 5), kept(null, null), TODAY)).toBe(`since ${dayBack(5)}`);
  expect(
    laneNote(
      { ...kept(12, 5), spaceShort: true },
      { ...kept(12, 5), state: 'sameAsRegular' },
      TODAY,
    ),
  ).toBe(`since ${dayBack(5)}`);
});

test('a capped lane says "last" only while no event kind reaches past the cap', () => {
  // Saver after a few days: regular up to 12 h, events 5 d of up to 7 d.
  expect(laneNote(kept(0.4, 40, 0.5), kept(5, 20, 7), TODAY)).toBe(`since ${dayBack(5)}`);
  expect(laneNote(kept(8 * H, 40, 0.5), kept(0.5, 9), TODAY)).toBe('last 12 h');
});

test('a lane under a day back says "last N h" from now, never since today', () => {
  const none = { ...kept(null, null), state: 'sameAsRegular' as const };
  // Capped at 12 h, its footage only 2 h old.
  expect(laneNote(kept(2 * H, 40, 0.5), none, TODAY)).toBe('last 2 h');
  expect(laneNote(kept(5 * H, 40), none, TODAY)).toBe('last 5 h');
});

test('the legend: the room-left key has its faint swatch, the shortest camera is named', () => {
  const { container } = render(
    <RetentionTimeline
      numbers={LANES}
      today={TODAY}
      ranges={{ high: { min: 0.5, max: 29 }, low: null }}
    />,
  );
  expect(
    container.querySelector('[data-legend] [data-key="shades"] [data-shade="fits"]'),
  ).not.toBeNull();
  expect(container.querySelector('[data-legend] [data-key="range"]')?.textContent).toBe(
    'Shortest camera',
  );
});

/* ---------- Tips on hover ---------- */

const drawn = (container: HTMLElement, selector: string) => {
  const element = container.querySelector<HTMLElement>(selector);
  if (element === null) throw new Error(`nothing drawn at ${selector}`);
  return element;
};

test('hovering a solid run tips its kind, quality, what is kept now and since when; leaving hides it', async () => {
  const user = userEvent.setup();
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const run = drawn(container, '[data-lane="high"] [data-run="regular-now"]');
  await user.hover(run);
  expect(screen.getByText('Continuous, high quality')).toBeInTheDocument();
  expect(screen.getByText(`4 d, since ${dayBack(4)}`)).toBeInTheDocument();
  await user.unhover(run);
  expect(screen.queryByText(`4 d, since ${dayBack(4)}`)).toBeNull();
  expect(screen.queryByText('Continuous, high quality')).toBeNull();
});

test('a faint run tips how much more fits', async () => {
  const user = userEvent.setup();
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  await user.hover(drawn(container, '[data-lane="high"] [data-run="regular-fits"]'));
  expect(screen.getByText('Room for 9 d more')).toBeInTheDocument();
  await user.hover(drawn(container, '[data-lane="high"] [data-run="events-fits"]'));
  expect(screen.getByText('Events, high quality')).toBeInTheDocument();
  expect(screen.getByText('Room for 16 d more')).toBeInTheDocument();
  expect(screen.queryByText('Room for 9 d more')).toBeNull();
});

test('a cap tips "Up to" its length', async () => {
  const user = userEvent.setup();
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  await user.hover(drawn(container, '[data-lane="low"] [data-cap="regular"]'));
  expect(screen.getByText('Continuous, low quality')).toBeInTheDocument();
  expect(screen.getByText('Up to 12 h')).toBeInTheDocument();
});

test("the Fixed-days target has no tip (its label says it), the shortest camera's line tips its reach", async () => {
  const user = userEvent.setup();
  const short: KeptNumbers = { now: 5, fits: 20, cap: null, spaceShort: true, target: 30 };
  const numbers: CellNumbers = {
    ...LANES,
    regularHigh: short,
    eventHigh: { ...short, state: 'sameAsRegular' },
  };
  const { container } = render(
    <RetentionTimeline
      numbers={numbers}
      today={TODAY}
      ranges={{ high: { min: 0.5, max: 29 }, low: null }}
    />,
  );
  await user.hover(drawn(container, '[data-lane="high"] [data-target]'));
  expect(container.querySelector('[role="tooltip"]')).toBeNull();
  expect(screen.getAllByText('30 days set').length).toBe(1);
  await user.hover(drawn(container, '[data-lane="high"] [data-guaranteed]'));
  expect(screen.getAllByText('Shortest camera').length).toBe(2);
  expect(screen.getByText('12 h')).toBeInTheDocument();
});

test('the hatched older days tip nothing', async () => {
  // The hatching lets the pointer through to what is drawn; even an event on it finds no tip.
  const user = userEvent.setup({ pointerEventsCheck: 0 });
  const long: CellNumbers = { ...LANES, eventHigh: kept(2, 200) };
  const { container } = render(<RetentionTimeline numbers={long} today={TODAY} />);
  const hatched = drawn(container, '[data-compressed]');
  expect(getComputedStyle(hatched).pointerEvents).toBe('none');
  await user.hover(hatched);
  expect(container.querySelector('[role="tooltip"]')).toBeNull();
});

test('on touch a tap shows the tip and a tap elsewhere hides it', async () => {
  const user = userEvent.setup();
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  await user.pointer({
    keys: '[TouchA]',
    target: drawn(container, '[data-lane="low"] [data-cap]'),
  });
  expect(screen.getByText('Up to 12 h')).toBeInTheDocument();
  await user.pointer({ keys: '[TouchA]', target: document.body });
  expect(screen.queryByText('Up to 12 h')).toBeNull();
});

/* ---------- PR 539 review ---------- */

test('an events run kept now tips its own span, both dates; the regular run stays "since"', async () => {
  const user = userEvent.setup();
  const numbers: CellNumbers = { ...LANES, regularHigh: kept(4, 13), eventHigh: kept(20, 29) };
  const { container } = render(<RetentionTimeline numbers={numbers} today={TODAY} />);
  await user.hover(drawn(container, '[data-lane="high"] [data-run="events-now"]'));
  expect(screen.getByText('Events, high quality')).toBeInTheDocument();
  expect(screen.getByText(`7 d, ${dayBack(20)} to ${dayBack(13)}`)).toBeInTheDocument();
  await user.hover(drawn(container, '[data-lane="high"] [data-run="regular-now"]'));
  expect(screen.getByText(`4 d, since ${dayBack(4)}`)).toBeInTheDocument();
});

test('the tip ids drawn are the ids the tips are worked out under: one source', () => {
  const ranges = { high: { min: 0.5, max: 29 }, low: null };
  const { container } = render(<RetentionTimeline numbers={LANES} today={TODAY} ranges={ranges} />);
  const drawnIds = [...container.querySelectorAll('[data-tip]')].map((e) =>
    e.getAttribute('data-tip'),
  );
  const worked = [
    ...Object.keys(
      laneTips(
        'high',
        ['regularHigh', 'eventHigh'],
        LANES.regularHigh,
        LANES.eventHigh,
        ranges.high,
        TODAY,
      ),
    ),
    ...Object.keys(
      laneTips(
        'low',
        ['regularLow', 'eventLow'],
        LANES.regularLow,
        LANES.eventLow,
        ranges.low,
        TODAY,
      ),
    ),
  ];
  expect([...drawnIds].sort()).toEqual([...worked].sort());
});

test("a cap's pointer area reaches outward from its run: a 14 px run keeps all but 1 px for its own tip", () => {
  const css = readFileSync('src/screens/settings/RetentionTimeline.module.css', 'utf8');
  const rule = (selector: string) =>
    new RegExp(`(^|\\n)${selector.replace(/[.:]/g, (c) => `\\${c}`)} \\{([^}]*)\\}`).exec(
      css,
    )?.[2] ?? '';
  const cap = rule('.cap');
  const area = rule('.cap::after');
  // The mark is 2 px wide, centred on the run's end: 1 px of it lies over the run.
  expect(cap).toMatch(/width: 2px/);
  expect(cap).toMatch(/margin-left: -1px/);
  // Its pointer area ends at the mark's own right edge and reaches only away from the run.
  expect(area).toMatch(/right: 0/);
  expect(area).toMatch(/left: -\d+px/);
  expect(area).not.toMatch(/width/);
});

test('ChartTooltip has a one-fact form: a heading and one line, no empty value', () => {
  const { container } = render(
    <ChartTooltip heading="Continuous, high quality" line="4 d, since Nov 25" />,
  );
  expect(screen.getByText('4 d, since Nov 25')).toBeInTheDocument();
  expect(container.querySelectorAll('[role="tooltip"] > *').length).toBe(2);
});

test("the tip follows the pointer's x, under its lane, and above it where under would cover the dates", () => {
  const lane = { left: 100, right: 500, top: 60, bottom: 72 };
  const tip = { width: 120, height: 44 };
  // Beside the pointer, not the run's middle.
  expect(tipPlace({ x: 200, lane, ticksTop: 200, tip, boxWidth: 600 })).toEqual({
    left: 208,
    top: 76,
  });
  // Clamped to the lane.
  expect(tipPlace({ x: 20, lane, ticksTop: 200, tip, boxWidth: 600 }).left).toBe(108);
  // Under the low lane it would cover the dates: above the lane instead.
  expect(tipPlace({ x: 200, lane, ticksTop: 100, tip, boxWidth: 600 })).toEqual({
    left: 208,
    top: 12,
  });
});

/* ---------- A camera just added: an early estimate from its live bitrate ---------- */

const EARLY = 'Early estimate: it firms up after an hour of recording.';

test('a provisional estimate draws its projection and says once, quietly, that it is early', () => {
  const kept: KeptNumbers = { now: 2 / 24, fits: 37, cap: null };
  const { container } = render(
    <RetentionTimeline
      numbers={{ regularHigh: kept, regularLow: kept, eventHigh: kept, eventLow: kept }}
      provisional
    />,
  );
  const line = screen.getByText(EARLY);
  expect(line.closest('[aria-live="polite"]')).not.toBeNull();
  expect(screen.getByRole('img').contains(line)).toBe(false);
  expect(screen.queryByText(/^Not estimated yet/)).toBeNull();
  expect(container.querySelectorAll('[aria-live="polite"]').length).toBe(1);
  expect(EARLY).not.toMatch(/·|…/);
  // The room left is drawn as for any camera: a faint part of the lane.
  expect(container.querySelector('[data-shade="fits"]')).not.toBeNull();
});

test('a measured estimate says nothing about being early', () => {
  const kept: KeptNumbers = { now: 5, fits: 37, cap: null };
  render(
    <RetentionTimeline
      numbers={{ regularHigh: kept, regularLow: kept, eventHigh: kept, eventLow: kept }}
    />,
  );
  expect(screen.queryByText(EARLY)).toBeNull();
});

test('a just-added camera with provisional streams gets a projection, not "Not estimated yet"', () => {
  const early = (role: 'main' | 'sub', rate: number): StreamEstimate => ({
    cameraId: 'gate',
    stream: role,
    budgetBytes: rate * 37,
    usedBytes: (rate * 2) / 24,
    bytesPerDay: rate,
    estimatedDays: 37,
    oldest: new Date(Date.UTC(2026, 11, 8, 10)).toISOString(),
    settled: false,
    provisional: true,
  });
  const storage: StorageHealth = {
    limitBytes: 1e12,
    usedBytes: 1e9,
    filesystemBytes: 2e12,
    reachDays: 37,
    totalDays: 37,
    limitedByFreeSpace: false,
    strategy: 'space',
    streams: [early('main', 64.8e9), early('sub', 6.48e9)],
    deletedCameras: [],
  };
  const numbers = cameraNumbers({
    id: 'gate',
    read: () => null,
    storage,
    streams: storage.streams,
    today: Date.UTC(2026, 11, 8, 12),
  });
  expect(numbers?.regularHigh.fits).not.toBeNull();
  expect(numbers && formatKept(numbers.regularLow)).not.toBe('Not estimated yet');
});
