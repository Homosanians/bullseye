import type { StreamEstimate } from '../../api/types';

/*
 * What an event footage mode costs, worked out in the browser from the measured figures the media core reports, so
 * the line under the mode shows the value on screen, saved or not. The rules are the planner's (EventFootageRules in the media core):
 * the mode covers the streams its quality names; days protect a stream's event footage younger than its days, and under fixed days
 * keep it that long; a share protects the newest event footage up to its part of the space and keeps nothing longer.
 */

export type EventMode = 'off' | 'days' | 'share';
export type EventQuality = 'split' | 'hq' | 'lq';
type Role = 'main' | 'sub';

/** The values of the event footage rows, as the page holds them. */
export interface EventChoice {
  mode: EventMode;
  hqDays: number;
  lqDays: number;
  /** Percent of the space for recordings, 1 to 90. */
  percent: number;
  quality: EventQuality;
  /** The share is split by `hqShare`, not as the camera's own footage is. */
  own: boolean;
  /** Percent of the share for the main stream, 10 to 90. */
  hqShare: number;
}

/** What else decides the history: the strategy and its numbers. */
export interface RetentionContext {
  strategy: 'space' | 'days';
  /** Fixed days: how long each stream keeps its regular footage. */
  mainDays: number;
  subDays: number;
  /** Fixed days: the space for the streams given, in bytes. */
  limitBytes: number;
  /** Automatic: the age limit in days, or null for none. */
  maxDays: number | null;
  /**
   * The event log's days (`logs.event_days`): under Automatic with no age limit a share's event footage lives no longer
   * than the log keeps its event, whose row protects it (EventFootage.Protection); past that it is continuous footage.
   */
  eventLogDays?: number | null;
}

/** One stream class's history, in days: regular footage with the choice and with the mode off, and how far event footage reaches. */
export interface StreamCost {
  regular: number;
  regularOff: number;
  events: number;
  /**
   * Automatic, event footage covered: why it reaches no further than continuous footage. `full`: the share holds no more
   * days than continuous footage at the stream's event rate; `noEvents`: no event rate is measured yet. Absent when
   * events gain days, or the mode does not cover the stream.
   */
  noGain?: 'full' | 'noEvents';
}

export interface EventCost {
  mode: EventMode;
  main: StreamCost | null;
  sub: StreamCost | null;
}

export function covers(choice: EventChoice, role: Role): boolean {
  if (choice.mode === 'off') return false;
  if (choice.quality === 'hq') return role === 'main';
  if (choice.quality === 'lq') return role === 'sub';
  return true;
}

const clamp = (value: number, low: number, high: number) => Math.min(high, Math.max(low, value));

/** The most bytes of protected event footage each stream holds in share mode, out of its space: the planner's ShareCaps. */
export function shareCaps(
  choice: EventChoice,
  mainSpace: number,
  subSpace: number,
): { main: number; sub: number } {
  if (choice.mode !== 'share') return { main: 0, sub: 0 };
  const percent = clamp(choice.percent, 1, 90) / 100;
  const whole = Math.max(0, mainSpace) + Math.max(0, subSpace);
  if (choice.quality === 'hq') return { main: whole * percent, sub: 0 };
  if (choice.quality === 'lq') return { main: 0, sub: whole * percent };
  if (choice.own) {
    const high = clamp(choice.hqShare, 10, 90) / 100;
    return { main: whole * percent * high, sub: whole * percent * (1 - high) };
  }
  return { main: Math.max(0, mainSpace) * percent, sub: Math.max(0, subSpace) * percent };
}

interface Figures {
  rate: number;
  events: number;
  budget: number;
  used: number;
}

/** The streams of one class summed: the global page shows the box, a camera's panel its own two streams. */
function figuresOf(streams: readonly StreamEstimate[], role: Role): Figures | null {
  const mine = streams.filter((stream) => stream.stream === role && !stream.settled);
  const rate = mine.reduce((sum, stream) => sum + (stream.bytesPerDay ?? 0), 0);
  if (mine.length === 0 || rate <= 0) return null;
  const events = mine.reduce((sum, stream) => sum + (stream.eventBytesPerDay ?? 0), 0);
  return {
    rate,
    events: Math.min(rate, events),
    budget: mine.reduce((sum, stream) => sum + stream.budgetBytes, 0),
    used: mine.reduce((sum, stream) => sum + stream.usedBytes, 0),
  };
}

/** The days protected event footage of a class reaches before space decides: its days, or what its share holds at its rate. */
function protectedDays(choice: EventChoice, role: Role, figures: Figures, cap: number): number {
  if (choice.mode === 'days') return role === 'main' ? choice.hqDays : choice.lqDays;
  return figures.events > 0 ? cap / figures.events : 0;
}

/** Automatic retention: each class has its budget; protected event footage takes its bytes from the class's own regular footage. */
function spaceCost(
  choice: EventChoice,
  role: Role,
  figures: Figures,
  cap: number,
  maxDays: number | null,
  eventLogDays: number | null,
): StreamCost {
  const limit = (days: number) => (maxDays === null ? days : Math.min(days, maxDays));
  const off = figures.budget / figures.rate;
  if (!covers(choice, role)) {
    return { regular: limit(off), regularOff: limit(off), events: limit(off) };
  }
  if (figures.events <= 0) {
    return { regular: limit(off), regularOff: limit(off), events: limit(off), noGain: 'noEvents' };
  }
  // Event footage within its protection, but no further than the budget holds of it alone.
  const held = Math.min(protectedDays(choice, role, figures, cap), figures.budget / figures.events);
  // A share with no age limit: no longer than the event log keeps the event.
  const logDays = choice.mode === 'share' && maxDays === null ? (eventLogDays ?? null) : null;
  const reach = logDays === null ? held : Math.min(held, logDays);
  if (reach <= off) {
    // A share that holds no more days than continuous footage: events gain nothing (days mode says its own days); one
    // held to the event log's days is not full.
    return {
      regular: limit(off),
      regularOff: limit(off),
      events: limit(off),
      ...(choice.mode === 'share' && held <= off ? { noGain: 'full' as const } : {}),
    };
  }
  const regular =
    figures.rate > figures.events
      ? Math.max(0, (figures.budget - figures.events * reach) / (figures.rate - figures.events))
      : 0;
  return { regular: limit(regular), regularOff: limit(off), events: limit(reach) };
}

/**
 * Fixed days: regular footage is kept for its days unless the space runs out first, and then every class shrinks by the same
 * fraction, regular footage before protected event footage. Event footage in days mode is kept up to its days.
 */
function daysCost(
  choice: EventChoice,
  classes: { role: Role; figures: Figures; days: number; cap: number }[],
  limitBytes: number,
): Map<Role, StreamCost> {
  const eventDaysAt = (entry: (typeof classes)[number], fraction: number) => {
    const regular = entry.days * fraction;
    if (!covers(choice, entry.role) || entry.figures.events <= 0) return regular;
    const shielded = protectedDays(choice, entry.role, entry.figures, entry.cap);
    // A share keeps nothing past the days; days keep event footage up to theirs, never shorter than regular.
    return Math.max(regular, choice.mode === 'share' ? Math.min(entry.days, shielded) : shielded);
  };
  const bytesAt = (fraction: number) =>
    classes.reduce(
      (sum, entry) =>
        sum +
        (entry.figures.rate - entry.figures.events) * entry.days * fraction +
        entry.figures.events * eventDaysAt(entry, fraction),
      0,
    );
  const asked = classes.reduce((sum, entry) => sum + entry.figures.rate * entry.days, 0);
  const off = asked > 0 ? Math.min(1, limitBytes / asked) : 1;

  let fraction = 1;
  let squeeze = 1;
  if (bytesAt(1) > limitBytes) {
    if (bytesAt(0) >= limitBytes) {
      // Only protected event footage is left, and not all of it fits.
      fraction = 0;
      squeeze = bytesAt(0) > 0 ? limitBytes / bytesAt(0) : 0;
    } else {
      let low = 0;
      let high = 1;
      for (let step = 0; step < 50; step += 1) {
        const middle = (low + high) / 2;
        if (bytesAt(middle) > limitBytes) high = middle;
        else low = middle;
      }
      fraction = low;
    }
  }
  return new Map(
    classes.map((entry) => [
      entry.role,
      {
        regular: entry.days * fraction,
        regularOff: entry.days * off,
        events: eventDaysAt(entry, fraction) * squeeze,
      },
    ]),
  );
}

/** What the choice costs, from the measured figures of the streams given; null while no stream has a measured rate. */
export function eventCost(
  streams: readonly StreamEstimate[],
  choice: EventChoice,
  context: RetentionContext,
): EventCost | null {
  const main = figuresOf(streams, 'main');
  const sub = figuresOf(streams, 'sub');
  if (!main && !sub) return null;
  const space = context.strategy === 'space';
  const caps = shareCaps(
    choice,
    space ? (main?.budget ?? 0) : (main?.used ?? 0),
    space ? (sub?.budget ?? 0) : (sub?.used ?? 0),
  );
  if (space) {
    return {
      mode: choice.mode,
      main:
        main &&
        spaceCost(choice, 'main', main, caps.main, context.maxDays, context.eventLogDays ?? null),
      sub:
        sub &&
        spaceCost(choice, 'sub', sub, caps.sub, context.maxDays, context.eventLogDays ?? null),
    };
  }
  const classes = [
    ...(main
      ? [{ role: 'main' as const, figures: main, days: context.mainDays, cap: caps.main }]
      : []),
    ...(sub ? [{ role: 'sub' as const, figures: sub, days: context.subDays, cap: caps.sub }] : []),
  ];
  const costs = daysCost(choice, classes, context.limitBytes);
  return { mode: choice.mode, main: costs.get('main') ?? null, sub: costs.get('sub') ?? null };
}

const oneDecimal = (days: number) => days.toFixed(1);

/**
 * The line under the mode, one short line. Off: "Event footage ages with the rest: high quality 9.0 days, low quality 30.0 days".
 * On: "Regular footage: high quality 8.7 days (9.0 with the mode off), low quality 30.0 days. Event footage: high quality 30.0 days,
 * low quality 30.0 days".
 */
export function eventCostText(cost: EventCost): string {
  const named: [string, StreamCost][] = [];
  if (cost.main) named.push(['high quality', cost.main]);
  if (cost.sub) named.push(['low quality', cost.sub]);
  if (cost.mode === 'off') {
    return `Event footage ages with the rest: ${named.map(([name, stream]) => `${name} ${oneDecimal(stream.regularOff)} days`).join(', ')}`;
  }
  const regular = named
    .map(([name, stream]) => {
      const changed = oneDecimal(stream.regular) !== oneDecimal(stream.regularOff);
      return `${name} ${oneDecimal(stream.regular)} days${changed ? ` (${oneDecimal(stream.regularOff)} with the mode off)` : ''}`;
    })
    .join(', ');
  const events = named
    .map(([name, stream]) => `${name} ${oneDecimal(stream.events)} days`)
    .join(', ');
  return `Regular footage: ${regular}. Event footage: ${events}`;
}

/** One card of the cost under the mode: a name, one line per stream class, and an optional hint. */
export interface EventCostCard {
  key: 'regular' | 'events';
  lines: { role: 'main' | 'sub'; days: number }[];
  /** Regular footage: how long it would be kept with the mode off, when that differs. */
  off: { role: 'main' | 'sub'; days: number }[] | null;
}

/**
 * The cost as two cards, regular footage and event footage, each with its high and low quality
 * history (the sentence was not as clear as the cards above it). Null while
 * the mode is off: then there is nothing to compare.
 */
export function eventCostCards(cost: EventCost): EventCostCard[] | null {
  if (cost.mode === 'off') return null;
  const named: ['main' | 'sub', StreamCost][] = [];
  if (cost.main) named.push(['main', cost.main]);
  if (cost.sub) named.push(['sub', cost.sub]);
  const changed = named.some(
    ([, stream]) => oneDecimal(stream.regular) !== oneDecimal(stream.regularOff),
  );
  return [
    {
      key: 'regular',
      lines: named.map(([role, stream]) => ({ role, days: stream.regular })),
      off: changed ? named.map(([role, stream]) => ({ role, days: stream.regularOff })) : null,
    },
    {
      key: 'events',
      lines: named.map(([role, stream]) => ({ role, days: stream.events })),
      off: null,
    },
  ];
}
