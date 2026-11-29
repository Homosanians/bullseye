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
  datedReach,
  labelWidth,
  laneNote,
  laneRange,
  laneSegments,
  rangeNote,
  warp,
} from './settings/retentionCalendar';
import { RetentionTimeline } from './settings/RetentionTimeline';
import { formatDateWords } from '../time/boxTime';
import {
  ageLimitEffect,
  ageLimitLine,
  ageLimitRoom,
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

test('each lane says its quality and its reach as dates; a capped lane says last 12 h', () => {
  render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const notes = [...document.querySelectorAll('[data-lane-note]')].map((note) => note.textContent);
  expect(notes).toEqual([`from ${dayBack(4)}, fits back to ${dayBack(29)}`, 'last 12 h']);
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

test('the legend shows only what the timeline draws: paired swatches, the shades, the cap', () => {
  const { container, unmount } = render(<RetentionTimeline numbers={LANES} today={TODAY} />);
  const keys = () =>
    [...container.querySelectorAll('[data-legend] [data-key]')].map((key) => key.textContent);
  expect(keys()).toEqual(['Regular', 'Events', 'darker kept now, paler fits', 'Cap']);
  // Each kind's swatch pairs its solid and its pale shade.
  expect(
    container.querySelectorAll('[data-legend] [data-key="regular"] [data-shade]'),
  ).toHaveLength(2);
  unmount();
  const plain: CellNumbers = {
    regularHigh: kept(4, 13),
    regularLow: kept(5, 20),
    eventHigh: { ...kept(4, 13), state: 'sameAsRegular' },
    eventLow: { ...kept(5, 20), state: 'sameAsRegular' },
  };
  const again = render(<RetentionTimeline numbers={plain} today={TODAY} />);
  expect(
    [...again.container.querySelectorAll('[data-legend] [data-key]')].map((key) => key.textContent),
  ).toEqual(['Regular', 'darker kept now, paler fits']);
});

/* ---------- Final reviews of PR 533 ---------- */

const UTC = 'UTC';
const labelOf = (at: number, year = false) =>
  formatDateWords(at, year ? { timeZone: UTC } : { timeZone: UTC, year: false });

test('ticks are calendar steps: days, weeks on one weekday, the 1st of the month, years', () => {
  const at = Date.parse('2026-11-29T12:00:00Z');
  const days = calendarTicks(10, null, at, UTC).filter((tick) => tick.anchor === 'middle');
  // Each midnight of the days between.
  expect(days.map((tick) => tick.label)).toEqual(
    [1, 2, 3, 4, 5, 6, 7, 8, 9].map((n) =>
      labelOf(Date.parse('2026-11-29T00:00:00Z') - n * 86_400_000),
    ),
  );
  const weeks = calendarTicks(40, null, at, UTC).filter((tick) => tick.anchor === 'middle');
  expect(
    new Set(weeks.map((tick) => new Date(at - tick.daysAgo * 86_400_000).getUTCDay())),
  ).toEqual(new Set([1]));
  const months = calendarTicks(200, null, at, UTC).filter((tick) => tick.anchor === 'middle');
  expect(months.every((tick) => new Date(at - tick.daysAgo * 86_400_000).getUTCDate() === 1)).toBe(
    true,
  );
  const years = calendarTicks(1200, null, at, UTC).filter((tick) => tick.anchor === 'middle');
  expect(years.map((tick) => tick.label)).toEqual(['2026', '2025', '2024']);
});

test("today's end is right-anchored with today's date, the far end left-anchored", () => {
  const at = Date.parse('2026-11-29T12:00:00Z');
  const ticks = calendarTicks(40, 400, at, UTC);
  expect(ticks[0]).toEqual({ daysAgo: 0, label: labelOf(at), anchor: 'end' });
  expect(ticks.at(-1)).toMatchObject({ daysAgo: 40, anchor: 'start' });
});

test("a January today with a span into last year: last year's dates carry their year", () => {
  const at = Date.parse('2027-01-10T12:00:00Z');
  const ticks = calendarTicks(40, null, at, UTC);
  for (const tick of ticks) {
    const year = new Date(at - tick.daysAgo * 86_400_000).getUTCFullYear();
    if (year === 2026) expect(tick.label).toMatch(/2026/);
    else expect(tick.label).not.toMatch(/202\d/);
  }
  expect(ticks.at(-1)?.label).toMatch(/2026/);
});

test('labels never collide: thinned by their anchored extents, too-close ticks dropped', () => {
  const at = Date.parse('2027-01-10T12:00:00Z');
  for (const [span, width] of [
    [10, 300],
    [40, 300],
    [200, 300],
    [1200, 300],
    [40, 1000],
    [400, 640],
  ] as const) {
    const ticks = calendarTicks(span, width, at, UTC);
    const extents = ticks
      .map((tick) => {
        const x = (calendarX(tick.daysAgo, span) / 100) * width;
        const w = labelWidth(tick.label);
        return tick.anchor === 'end'
          ? [x - w, x]
          : tick.anchor === 'start'
            ? [x, x + w]
            : [x - w / 2, x + w / 2];
      })
      .toSorted((a, b) => (a[0] ?? 0) - (b[0] ?? 0));
    for (let i = 1; i < extents.length; i++) {
      expect((extents[i]?.[0] ?? 0) - (extents[i - 1]?.[1] ?? 0)).toBeGreaterThanOrEqual(8);
    }
    expect(ticks[0]?.anchor).toBe('end');
    expect(ticks.at(-1)?.anchor).toBe('start');
  }
});

test('days are counted on the calendar in the zone, across a clock change', () => {
  // Berlin moved its clocks forward on 29 Mar 2026: that day had 23 hours. 00:30 on 30 Mar there.
  const at = Date.parse('2026-03-29T22:30:00Z');
  const ticks = calendarTicks(5, null, at, 'Europe/Berlin');
  const labels = ticks.map((tick) => tick.label);
  const berlin = (iso: string) =>
    formatDateWords(Date.parse(iso), { timeZone: 'Europe/Berlin', year: false });
  expect(labels[0]).toBe(berlin('2026-03-30T10:00:00Z'));
  expect(labels).toContain(berlin('2026-03-29T10:00:00Z'));
  expect(labels).toContain(berlin('2026-03-28T10:00:00Z'));
  expect(new Set(labels.slice(0, -1)).size).toBe(labels.length - 1);
  // The 29th began 23.5 hours before 00:30 on the 30th.
  const the29th = ticks.find((tick) => tick.label === berlin('2026-03-29T10:00:00Z'));
  expect(the29th?.daysAgo).toBeCloseTo(23.5 / 24, 6);
});

test('a capped regular lane says so: "last 12 h", and how far its events reach', () => {
  expect(laneNote(kept(8 * H, 40, 0.5), kept(3, 9), TODAY)).toBe(
    `last 12 h, events back to ${dayBack(9)}`,
  );
  expect(
    laneNote(kept(8 * H, 40, 0.5), { ...kept(8 * H, 40, 0.5), state: 'sameAsRegular' }, TODAY),
  ).toBe('last 12 h');
  // The cell itself says its cap.
  expect(datedReach(kept(8 * H, 40, 0.5), TODAY)).toBe('up to 12 h');
});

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

test('the global page: a lane reaches a range across cameras, the shortest drawn as guaranteed', () => {
  const cameras: CellNumbers[] = [
    {
      ...LANES,
      regularHigh: kept(0.2, 0.5, 0.5),
      eventHigh: { ...kept(0.2, 0.5), state: 'sameAsRegular' },
    },
    { ...LANES, regularHigh: kept(2, 4), eventHigh: { ...kept(2, 4), state: 'sameAsRegular' } },
  ];
  const range = laneRange(cameras, 'high');
  expect(range).toEqual({ min: 0.5, max: 4 });
  expect(rangeNote(range)).toBe('12 h to 4 d by camera');
  const { container } = render(
    <RetentionTimeline numbers={LANES} today={TODAY} ranges={{ high: range, low: null }} />,
  );
  const span = calendarSpan(LANES);
  expect(container.querySelector('[data-lane-row="high"] [data-lane-note]')?.textContent).toBe(
    '12 h to 4 d by camera',
  );
  const guaranteed = container.querySelector<HTMLElement>('[data-lane="high"] [data-guaranteed]');
  expect(guaranteed?.style.right).toBe(percent(0));
  expect(guaranteed?.style.width).toBe(percent(100 - calendarX(0.5, span)));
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

test('Fixed days: the target mark is labelled with its days', () => {
  const short: KeptNumbers = { now: 5, fits: 20, cap: null, spaceShort: true, target: 30 };
  const { container } = render(
    <RetentionTimeline
      numbers={{ ...LANES, regularHigh: short, eventHigh: { ...short, state: 'sameAsRegular' } }}
      today={TODAY}
    />,
  );
  expect(container.querySelector('[data-lane="high"] [data-target]')?.textContent).toBe('30 d');
});
