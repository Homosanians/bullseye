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
function useTwelveHour(): boolean {
  const box = useBoxFormat();
  if (box !== null) return box.clockFormat === '12h';
  return /[AP]M/i.test(formatClock(Date.UTC(2000, 0, 1, 20), { timeZone: 'UTC' }));
}

export interface TimeMenuProps {
  /** The box's zone (`useBoxFormat`): every day edge and every word of the menu is in it. */
  zone: string;
  now: number;
  range: EventRange;
  onChange: (range: EventRange) => void;
  /** The label "Time" is read out only (the header of a narrower page). */
  hideLabel?: boolean;
  className?: string;
}

/**
 * The time of the Events page's search: a field with the range in words that opens the time menu
 * (a `Popover`, a `BottomSheet` on a phone, as `DatePickerPopover`). Days come first: a first and
 * a last day on one calendar, each with an optional time on the box's clock, applied by "Show these
 * days". The presets stay under them, in a `Select`, and apply at once.
 */
export function TimeMenu({
  zone,
  now,
  range,
  onChange,
  hideLabel = false,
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
  const menu: ReactNode = (
    <div className={styles.timeMenuBody}>
      <DaysPicker
        zone={zone}
        now={now}
        range={range}
        onApply={(picked) => {
          onChange(picked);
          close(true);
        }}
      />
      <Select
        label={t('searchTime.quick')}
        options={PRESETS.map((value) => ({ value, label: presetWords(value, t) }))}
        // A range of days is none of them: the field says so, and it is picked above.
        placeholder={t('searchTime.daysAbove')}
        value={typeof range === 'string' ? range : ''}
        onChange={(event) => {
          onChange(event.target.value as RangePreset | 'any');
          close(true);
        }}
      />
    </div>
  );
  return (
    <div ref={root} className={`${fieldStyles.field} ${className ?? ''}`}>
      <span id={labelId} className={hideLabel ? 'sr-only' : fieldStyles.label}>
        {t('searchTime.label')}
      </span>
      <SelectField
        ref={setTrigger}
        shown={words}
        title={words}
        aria-label={`${t('searchTime.label')}: ${words}`}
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

/** The days of the menu: one calendar for the from-day and the to-day, the optional times, and Show. */
function DaysPicker({
  zone,
  now,
  range,
  onApply,
}: {
  zone: string;
  now: number;
  range: EventRange;
  onApply: (range: { from: number; to: number }) => void;
}) {
  const { t } = useTranslation('core');
  const headingId = useId();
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
  const dayWords = (day: string) => {
    const at = clock.dayOfDateValue(day);
    return at === null ? '' : formatDateWords(at.fromMs, { timeZone: zone, year: false });
  };

  return (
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
          }}
        />
        <TextInput
          label={t('searchTime.endTime')}
          placeholder={example}
          value={times.to}
          error={toRefusal}
          onChange={(event) => {
            setTimes({ ...times, to: event.target.value });
          }}
        />
      </div>
      <Button
        variant="primary"
        block
        disabled={picked === null}
        onClick={() => {
          if (picked !== null) onApply(picked);
        }}
      >
        {t('searchTime.show')}
      </Button>
    </section>
  );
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
