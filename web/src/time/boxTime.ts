import {
  createContext,
  createElement,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from 'react';
import { useApi } from '../api/context';
import type { BoxTime } from '../api/types';

/*
 * The box's time settings as the app shows them: one zone, a 24-hour or 12-hour
 * clock and an order of day, month and year. Every time the app writes goes through the helpers
 * here or through a `ZoneClock` built from the same settings. Until the box has answered, and
 * where no provider is mounted (a test of one screen), they fall back to the browser's own
 * zone and locale.
 */

export type ClockFormat = BoxTime['clockFormat'];
export type DateFormat = BoxTime['dateFormat'];

/** What the helpers need of the box's answer. */
export interface BoxFormat {
  zone: string;
  clockFormat: ClockFormat;
  dateFormat: DateFormat;
}

let current: BoxFormat | null = null;
const listeners = new Set<() => void>();

/** Sets the formats every helper uses; null goes back to the browser's (before the first answer). */
export function setBoxFormat(next: BoxFormat | null): void {
  const same =
    next === current ||
    (next !== null &&
      current !== null &&
      next.zone === current.zone &&
      next.clockFormat === current.clockFormat &&
      next.dateFormat === current.dateFormat);
  if (same) return;
  current = next;
  for (const listener of listeners) listener();
}

function subscribe(onChange: () => void) {
  listeners.add(onChange);
  return () => {
    listeners.delete(onChange);
  };
}

/** The formats now in force, or null before the first answer. A component using it redraws when they change. */
export function useBoxFormat(): BoxFormat | null {
  return useSyncExternalStore(subscribe, () => current);
}

/** Whether the box writes its clock in 12 hours, as `formatClock` does (its fallback included). */
export function useTwelveHour(): boolean {
  const box = useBoxFormat();
  if (box !== null) return box.clockFormat === '12h';
  return /[AP]M/i.test(formatClock(Date.UTC(2000, 0, 1, 20), { timeZone: 'UTC' }));
}

/** The formats now in force, for code that is not a component. */
export function boxFormat(): BoxFormat | null {
  return current;
}

/** The provider's value: the box's last answer, and a way to ask again or to apply a saved change. */
export interface BoxTimeValue {
  time: BoxTime | null;
  /** Asks the box again. */
  refresh: () => void;
  /** Takes saved settings as the answer at once (the box confirms at the next refresh). */
  apply: (changes: Partial<Pick<BoxTime, 'zone' | 'clockFormat' | 'dateFormat'>>) => void;
}

const NONE: BoxTimeValue = {
  time: null,
  refresh: () => undefined,
  apply: () => undefined,
};

const BoxTimeContext = createContext<BoxTimeValue>(NONE);

/** The box's time answer: its zone, formats and NTP state. `time` is null until the first answer. */
export function useBoxTime(): BoxTimeValue {
  return useContext(BoxTimeContext);
}

/** The provider asks again this often, and whenever the page gets the focus back. */
/** Counts the saves taken in with `apply`: an answer to a request sent before one is out of date. */
let saveCount = 0;

export const BOX_TIME_REFRESH_MS = 15 * 60_000;

/**
 * Asks the box for its time settings, and again on focus and every 15 minutes. While the box has
 * not answered (or cannot be reached) the helpers keep the browser's zone and locale.
 */
export function BoxTimeProvider({ children }: { children: ReactNode }) {
  const api = useApi();
  const [time, setTime] = useState<BoxTime | null>(null);

  const load = useCallback(() => {
    const sentAfter = saveCount;
    api.getBoxTime().then(
      (answer) => {
        if (saveCount === sentAfter) setTime(answer);
      },
      () => undefined,
    );
  }, [api]);
  useEffect(() => {
    load();
    const timer = window.setInterval(load, BOX_TIME_REFRESH_MS);
    const onFocus = () => {
      load();
    };
    window.addEventListener('focus', onFocus);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener('focus', onFocus);
      setBoxFormat(null);
    };
  }, [load]);
  useEffect(() => {
    if (time) {
      setBoxFormat({ zone: time.zone, clockFormat: time.clockFormat, dateFormat: time.dateFormat });
    }
  }, [time]);
  const value = useMemo<BoxTimeValue>(
    () => ({
      time,
      refresh: load,
      apply: (changes) => {
        saveCount += 1;
        setTime((last) => (last ? { ...last, ...changes } : last));
        // The box confirms (or corrects) what was saved.
        load();
      },
    }),
    [time, load],
  );
  return createElement(BoxTimeContext, { value }, children);
}

const ms = (at: Date | number | string) =>
  at instanceof Date ? at.getTime() : new Date(at).getTime();

export interface ClockOptions {
  /** Seconds after the minutes. */
  seconds?: boolean;
  /** Overrides the box's zone (a camera's own zone). */
  timeZone?: string;
  /** For a caller that holds the formats itself; null is the browser's. */
  format?: BoxFormat | null;
}

const formats = new Map<string, Intl.DateTimeFormat>();
/** The format kept under `key`, made once: making one is slow, and a long list formats every row. */
export function cached(key: string, make: () => Intl.DateTimeFormat): Intl.DateTimeFormat {
  let format = formats.get(key);
  if (!format) {
    format = make();
    formats.set(key, format);
  }
  return format;
}

const zoneOption = (timeZone: string | undefined) => (timeZone ? { timeZone } : {});

/** `15:05` on the 24-hour clock, `3:05 PM` on the 12-hour one. */
export function formatClock(at: Date | number | string, options: ClockOptions = {}): string {
  const box = options.format === undefined ? current : options.format;
  const seconds = options.seconds === true;
  if (box === null) {
    return cached(`fallback-clock-${String(seconds)}-${options.timeZone ?? ''}`, () => {
      return new Intl.DateTimeFormat(undefined, {
        hour: 'numeric',
        minute: '2-digit',
        ...(seconds ? { second: '2-digit' as const } : {}),
        ...zoneOption(options.timeZone),
      });
    }).format(ms(at));
  }
  const zone = options.timeZone ?? box.zone;
  const h24 = box.clockFormat === '24h';
  return cached(`clock-${zone}-${String(h24)}-${String(seconds)}`, () => {
    return new Intl.DateTimeFormat('en-US', {
      timeZone: zone,
      hour: h24 ? '2-digit' : 'numeric',
      minute: '2-digit',
      ...(seconds ? { second: '2-digit' as const } : {}),
      ...(h24 ? { hourCycle: 'h23' as const } : { hour12: true }),
    });
  }).format(ms(at));
}

/** `13/10/2026`, `10/13/2026` or `2026-10-13`, by the box's date format; the browser's medium date before its answer. */
export function formatDate(
  at: Date | number | string,
  options: Pick<ClockOptions, 'timeZone' | 'format'> = {},
): string {
  const box = options.format === undefined ? current : options.format;
  if (box === null) {
    return cached(`fallback-date-${options.timeZone ?? ''}`, () => {
      return new Intl.DateTimeFormat(undefined, {
        dateStyle: 'medium',
        ...zoneOption(options.timeZone),
      });
    }).format(ms(at));
  }
  const zone = options.timeZone ?? box.zone;
  const parts = cached(`date-${zone}`, () => {
    return new Intl.DateTimeFormat('en-US', {
      timeZone: zone,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
    });
  }).formatToParts(ms(at));
  const part = (type: string) => parts.find((candidate) => candidate.type === type)?.value ?? '';
  const [year, month, day] = [part('year'), part('month'), part('day')];
  if (box.dateFormat === 'ymd') return `${year}-${month}-${day}`;
  return box.dateFormat === 'mdy' ? `${month}/${day}/${year}` : `${day}/${month}/${year}`;
}

/** A date and a time: `13/10/2026, 15:05`. */
export function formatDateTime(at: Date | number | string, options: ClockOptions = {}): string {
  const box = options.format === undefined ? current : options.format;
  if (box === null) {
    return cached(
      `fallback-datetime-${String(options.seconds === true)}-${options.timeZone ?? ''}`,
      () => {
        return new Intl.DateTimeFormat(undefined, {
          dateStyle: 'medium',
          timeStyle: options.seconds === true ? 'medium' : 'short',
          ...zoneOption(options.timeZone),
        });
      },
    ).format(ms(at));
  }
  return `${formatDate(at, options)}, ${formatClock(at, options)}`;
}

/** A date with the month in words, in the box's order: `Nov 01, 2026`, `01 Nov 2026` or `2026 Nov 01`. */
export function formatDateWords(
  at: Date | number | string,
  options: Pick<ClockOptions, 'timeZone' | 'format'> & { year?: boolean } = {},
): string {
  const box = options.format === undefined ? current : options.format;
  const zone = options.timeZone ?? box?.zone;
  const parts = cached(`words-${zone ?? ''}`, () => {
    return new Intl.DateTimeFormat('en-US', {
      ...zoneOption(zone),
      month: 'short',
      day: '2-digit',
      year: 'numeric',
    });
  }).formatToParts(ms(at));
  const part = (type: string) => parts.find((candidate) => candidate.type === type)?.value ?? '';
  const [year, month, day] = [part('year'), part('month'), part('day')];
  if (options.year === false) {
    const plain = String(Number(day));
    return box?.dateFormat === 'dmy' ? `${plain} ${month}` : `${month} ${plain}`;
  }
  if (box?.dateFormat === 'dmy') return `${day} ${month} ${year}`;
  if (box?.dateFormat === 'ymd') return `${year} ${month} ${day}`;
  return `${month} ${day}, ${year}`;
}

/** The offset of a zone from UTC at a moment, as `UTC+2` or `UTC+5:30`; empty if the zone is unknown. */
export function zoneOffsetLabel(zone: string, at: Date | number = Date.now()): string {
  try {
    const name = new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'shortOffset' })
      .formatToParts(ms(at))
      .find((part) => part.type === 'timeZoneName')?.value;
    if (name === undefined) return '';
    return name === 'GMT' ? 'UTC' : name.replace('GMT', 'UTC').replace('−', '-');
  } catch {
    return '';
  }
}
