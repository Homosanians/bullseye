import { useCallback, useId, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { BottomSheet } from '../../components/BottomSheet';
import { Button } from '../../components/Button';
import { DatePicker } from '../../components/DatePicker';
import { Popover } from '../../components/Popover';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select, SelectField } from '../../components/Select';
import { TextInput } from '../../components/TextInput';
import fieldStyles from '../../components/TextInput.module.css';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { formatClock, formatDateWords, useBoxFormat } from '../../time/boxTime';
import { useDismiss } from '../useDismiss';
import { ZoneClock } from '../zoneClock';
import { rangeOf, type EventRange, type RangePreset } from './searchAddress';
import { wallInstant } from './searchZone';
import { timeOfDayOf, type TimeOfDay } from './timeOfDay';
import { clockText, daysOfRange, parseClockText, rangeOfDays, type DaysPick } from './timeRange';
import styles from './search.module.css';

/** The presets, in the order the menu lists them. */
const PRESETS: readonly (RangePreset | 'any')[] = [
  'any',
  '1h',
  '24h',
  'today',
  'yesterday',
  '7d',
  '30d',
];

/** A preset's name, as its field and the menu say it. */
function presetWords(preset: RangePreset | 'any', t: Translate): string {
  switch (preset) {
    case 'any':
      return t('searchTime.anyTime');
    case '1h':
      return t('searchTime.lastHour');
    case '24h':
      return t('searchTime.last24Hours');
    case 'today':
      return t('searchTime.today');
    case 'yesterday':
      return t('searchTime.yesterday');
    case '7d':
      return t('searchTime.last7Days');
    case '30d':
      return t('searchTime.last30Days');
  }
}

type Edge = 'from' | 'to';

/** Whether the box writes its clock in 12 hours, as `formatClock` does (its fallback included). */
export function useTwelveHour(): boolean {
  const box = useBoxFormat();
  if (box !== null) return box.clockFormat === '12h';
  return /[AP]M/i.test(formatClock(Date.UTC(2000, 0, 1, 20), { timeZone: 'UTC' }));
}

/** What the time menu applies: the range, and the hours of each day over it (absent for any hour). */
export interface TimeChoice {
  range: EventRange;
  timeOfDay?: TimeOfDay;
}

export interface TimeMenuProps {
  /** The box's zone (`useBoxFormat`): every day edge and every word of the menu is in it. */
  zone: string;
  now: number;
  range: EventRange;
  /** "Every day from 20:00 to 02:30" over the range; absent for any hour. */
  timeOfDay?: TimeOfDay;
  /** Show, or a quick range: the range and the hours together, so nothing typed is dropped. */
  onChange: (choice: TimeChoice) => void;
  /** The label "Time" is read out only (the header of a narrower page). */
  hideLabel?: boolean;
  /**
   * Offers "Any time" among the quick ranges (default). Off where a range must have two ends: a
   * re-analysis of footage (1f Task 19).
   */
  anyTime?: boolean;
  /**
   * Offers the hours of each day (default). Off where only one span of time is taken: a
   * re-analysis of footage reads every hour between its two ends.
   */
  hoursEachDay?: boolean;
  className?: string;
}

/**
 * The time of the Events page's search: a field with the range in words that opens the time menu
 * (a `Popover`, a `BottomSheet` on a phone, as `DatePickerPopover`). Days come first: a first and
 * a last day on one calendar, each with an optional time on the box's clock, then the hours of each
 * day, and one Show that applies them together. The presets stay under them, in a `Select`, and
 * apply at once with the hours as they stand.
 */
export function TimeMenu({
  zone,
  now,
  range,
  timeOfDay,
  onChange,
  hideLabel = false,
  anyTime = true,
  hoursEachDay = true,
  className,
}: TimeMenuProps) {
  const { t } = useTranslation('core');
  const labelId = useId();
  const boxId = useId();
  const root = useRef<HTMLDivElement>(null);
  const phone = useMediaQuery(PHONE_QUERY);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  // The sheet keeps its own Escape and scrim; the popover is dismissed as any popup of the page.
  useDismiss(open && !phone, root, close);

  const words = rangeWords(range, zone, t);
  // The hours are the results' chip; the field's title and name say them too.
  const whole =
    timeOfDay === undefined
      ? words
      : t('searchTime.withHours', { range: words, hours: timeOfDayWords(timeOfDay, t) });
  const menu: ReactNode = (
    <TimeForm
      zone={zone}
      now={now}
      range={range}
      timeOfDay={timeOfDay}
      anyTime={anyTime}
      hoursEachDay={hoursEachDay}
      onApply={(choice) => {
        onChange(choice);
        close(true);
      }}
    />
  );
  return (
    <div ref={root} className={`${fieldStyles.field} ${className ?? ''}`}>
      <span id={labelId} className={hideLabel ? 'sr-only' : fieldStyles.label}>
        {t('searchTime.label')}
      </span>
      <SelectField
        ref={setTrigger}
        shown={words}
        title={whole}
        aria-label={`${t('searchTime.label')}: ${whole}`}
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-controls={open ? boxId : undefined}
        onClick={() => {
          setOpen((was) => !was);
        }}
      />
      {open &&
        (phone ? (
          <BottomSheet
            title={t('searchTime.label')}
            onClose={() => {
              close(true);
            }}
          >
            {menu}
          </BottomSheet>
        ) : (
          <Popover
            anchor={trigger}
            id={boxId}
            placement="bottom-start"
            role="dialog"
            aria-label={t('searchTime.label')}
            className={styles.timeMenu}
            onTabOut={() => {
              close(true);
            }}
          >
            {menu}
          </Popover>
        ))}
    </div>
  );
}

/**
 * The form of the menu: one calendar for the first and the last day with their optional times, the
 * hours of each day, one Show for all of it, and the quick ranges.
 */
function TimeForm({
  zone,
  now,
  range,
  timeOfDay,
  anyTime,
  hoursEachDay,
  onApply,
}: {
  zone: string;
  now: number;
  range: EventRange;
  timeOfDay: TimeOfDay | undefined;
  anyTime: boolean;
  hoursEachDay: boolean;
  onApply: (choice: TimeChoice) => void;
}) {
  const { t } = useTranslation('core');
  const headingId = useId();
  const hoursId = useId();
  const twelve = useTwelveHour();
  const clock = new ZoneClock(zone);
  const [days, setDays] = useState<Pick<DaysPick, 'fromDay' | 'toDay'>>(() => {
    const instants = rangeOf(range, now, zone);
    // A preset starts the days from its own: "Last 24 hours" from yesterday to today, whole days.
    return daysOfRange(range === 'any' ? { from: now, to: now + 1 } : instants, zone);
  });
  // The times as typed, on the box's clock; a preset has none.
  const [times, setTimes] = useState(() => {
    const given = typeof range === 'string' ? null : daysOfRange(range, zone);
    return {
      from: clockText(given?.fromTime ?? '', twelve),
      to: clockText(given?.toTime ?? '', twelve),
    };
  });
  // A preset stays a preset ("Last 24 hours" keeps moving) until a day or a day's time is changed.
  const [daysTouched, setDaysTouched] = useState(false);
  const [hours, setHours] = useState(() => ({
    from: clockText(timeOfDay?.from ?? '', twelve),
    to: clockText(timeOfDay?.to ?? '', twelve),
  }));
  const [edge, setEdge] = useState<Edge>('from');
  // On open the focus is on the first day; then each change of the end being picked brings it back.
  const [focusRequest, setFocusRequest] = useState(1);
  const chooseEdge = (next: Edge) => {
    setEdge(next);
    setFocusRequest((count) => count + 1);
  };
  const fromTime = parseClockText(times.from);
  const toTime = parseClockText(times.to);
  const pick: DaysPick | null =
    fromTime === null || toTime === null ? null : { ...days, fromTime, toTime };
  const picked = pick === null ? null : rangeOfDays(pick, zone);
  const example = clockText('20:00', twelve);
  /** Why a time cannot be used, on its own field; none when it can. */
  const refusal = (time: string | null, day: string): string | undefined => {
    if (time === null) return t('searchTime.notATime', { example });
    if (time !== '' && wallInstant(zone, day, time) === null) return t('searchTime.skipped');
    return undefined;
  };
  const fromRefusal = refusal(fromTime, days.fromDay);
  // Both times usable and still no range: the end is not after the start, said on the end.
  const toRefusal =
    refusal(toTime, days.toDay) ??
    (pick !== null && picked === null && fromRefusal === undefined
      ? t('searchTime.endAfterStart')
      : undefined);
  // The hours of each day: both or neither, two different times of day.
  const hoursFrom = parseClockText(hours.from);
  const hoursTo = parseClockText(hours.to);
  const hoursFromRefusal = hoursFrom === null ? t('searchTime.notATime', { example }) : undefined;
  const hoursToRefusal =
    hoursTo === null
      ? t('searchTime.notATime', { example })
      : hoursFrom !== null && (hoursFrom === '') !== (hoursTo === '')
        ? t('searchTime.hoursBoth')
        : hoursFrom !== null && hoursFrom !== '' && hoursFrom === hoursTo
          ? t('searchTime.hoursSame')
          : undefined;
  const hoursOk = hoursFromRefusal === undefined && hoursToRefusal === undefined;
  const hoursWindow = hoursOk ? (timeOfDayOf(hoursFrom, hoursTo) ?? undefined) : undefined;
  const withHours = (next: EventRange): TimeChoice =>
    hoursWindow === undefined ? { range: next } : { range: next, timeOfDay: hoursWindow };
  const keptRange: EventRange | null = !daysTouched && typeof range === 'string' ? range : picked;
  const dayWords = (day: string) => {
    const at = clock.dayOfDateValue(day);
    return at === null ? '' : formatDateWords(at.fromMs, { timeZone: zone, year: false });
  };

  return (
    <div className={styles.timeMenuBody}>
      <section className={styles.timeMenuSection} aria-labelledby={headingId}>
        <h3 id={headingId} className={styles.timeMenuHeading}>
          {t('searchTime.days')}
        </h3>
        <SegmentedControl
          label={t('searchTime.pickedEdge')}
          fill
          options={[
            { value: 'from', label: t('searchTime.from', { day: dayWords(days.fromDay) }) },
            { value: 'to', label: t('searchTime.to', { day: dayWords(days.toDay) }) },
          ]}
          value={edge}
          onChange={chooseEdge}
        />
        <DatePicker
          label={edge === 'from' ? t('searchTime.pickFirst') : t('searchTime.pickLast')}
          value={edge === 'from' ? days.fromDay : days.toDay}
          span={{ from: days.fromDay, to: days.toDay }}
          focusRequest={focusRequest}
          today={clock.dateValue(now)}
          onPick={(day) => {
            if (edge === 'from') {
              // The last day follows a first day picked after it; the last day is picked next.
              setDays({ fromDay: day, toDay: day > days.toDay ? day : days.toDay });
              chooseEdge('to');
            } else {
              setDays({ toDay: day, fromDay: day < days.fromDay ? day : days.fromDay });
            }
            setDaysTouched(true);
          }}
        />
        <div className={styles.timeMenuTimes}>
          <TextInput
            label={t('searchTime.startTime')}
            placeholder={example}
            value={times.from}
            error={fromRefusal}
            onChange={(event) => {
              setTimes({ ...times, from: event.target.value });
              setDaysTouched(true);
            }}
          />
          <TextInput
            label={t('searchTime.endTime')}
            placeholder={example}
            value={times.to}
            error={toRefusal}
            onChange={(event) => {
              setTimes({ ...times, to: event.target.value });
              setDaysTouched(true);
            }}
          />
        </div>
      </section>
      {hoursEachDay && (
        <section className={styles.timeMenuSection} aria-labelledby={hoursId}>
          <h3 id={hoursId} className={styles.timeMenuHeading}>
            {t('searchTime.hoursEachDay')}
          </h3>
          <div className={styles.timeMenuTimes}>
            <TextInput
              label={t('searchTime.hoursFrom')}
              placeholder={example}
              value={hours.from}
              error={hoursFromRefusal}
              onChange={(event) => {
                setHours({ ...hours, from: event.target.value });
              }}
            />
            <TextInput
              label={t('searchTime.hoursTo')}
              placeholder={clockText('02:30', twelve)}
              value={hours.to}
              error={hoursToRefusal}
              onChange={(event) => {
                setHours({ ...hours, to: event.target.value });
              }}
            />
          </div>
        </section>
      )}
      <Button
        variant="primary"
        block
        disabled={keptRange === null || !hoursOk}
        onClick={() => {
          if (keptRange !== null && hoursOk) onApply(withHours(keptRange));
        }}
      >
        {t('searchTime.show')}
      </Button>
      <Select
        label={t('searchTime.quick')}
        options={PRESETS.filter((value) => anyTime || value !== 'any').map((value) => ({
          value,
          label: presetWords(value, t),
        }))}
        // A range of days is none of them: the field says so, and it is picked above.
        placeholder={t('searchTime.daysAbove')}
        value={typeof range === 'string' ? range : ''}
        onChange={(event) => {
          const preset = event.target.value as RangePreset | 'any';
          // The hours typed go with it; hours that are no window yet keep the ones applied.
          onApply(
            hoursOk
              ? withHours(preset)
              : timeOfDay === undefined
                ? { range: preset }
                : { range: preset, timeOfDay },
          );
        }}
      />
    </div>
  );
}

/** A window's times on the box's clock ("20:00 to 02:30", "8:00 PM to 2:30 AM"). */
function clockOf(time: string): string {
  const [hour = 0, minute = 0] = time.split(':').map(Number);
  return formatClock(Date.UTC(2000, 0, 1, hour, minute), { timeZone: 'UTC' });
}

/** "Every day, 20:00 to 02:30": the results' chip and the field's title. */
export function timeOfDayWords(timeOfDay: TimeOfDay, t: Translate): string {
  return t('searchTime.everyDayFromTo', {
    from: clockOf(timeOfDay.from),
    to: clockOf(timeOfDay.to),
  });
}

type Translate = ReturnType<typeof useTranslation<'core'>>['t'];

/**
 * A range in short words for its field: a preset by its name, whole days as "5 to 10 Nov" (one
 * day: "5 Nov"), and a range with times as "5 Nov, 20:00 to 10 Nov, 02:30".
 */
export function rangeWords(range: EventRange, zone: string, t: Translate): string {
  if (typeof range === 'string') {
    return presetWords(range, t);
  }
  const clock = new ZoneClock(zone);
  const pick = daysOfRange(range, zone);
  const lastMs = pick.toTime === '' ? range.to - 1 : range.to;
  const first = clock.parts(range.from);
  const last = clock.parts(lastMs);
  // A range across a new year says both years.
  const year = first.year !== last.year;
  const date = (ms: number) => formatDateWords(ms, { timeZone: zone, year });
  if (pick.fromTime === '' && pick.toTime === '') {
    if (pick.fromDay === pick.toDay) return date(range.from);
    let from = date(range.from);
    let to = date(lastMs);
    // One month: its name once ("5 to 10 Nov", "Nov 5 to 10").
    if (first.year === last.year && first.month === last.month) {
      if (/^\d/.test(from)) from = String(first.day);
      else to = String(last.day);
    }
    return t('searchTime.span', { from, to });
  }
  const at = (ms: number) =>
    t('searchTime.dayAt', { day: date(ms), time: formatClock(ms, { timeZone: zone }) });
  return t('searchTime.span', { from: at(range.from), to: at(range.to) });
}
