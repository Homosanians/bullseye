import { useCallback, useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../components/Button';
import { DatePicker } from '../../components/DatePicker';
import { Popover } from '../../components/Popover';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select, SelectField } from '../../components/Select';
import { TextInput } from '../../components/TextInput';
import fieldStyles from '../../components/TextInput.module.css';
import { formatClock, formatDateWords } from '../../time/boxTime';
import { useDismiss } from '../useDismiss';
import { ZoneClock } from '../zoneClock';
import { rangeOf, type EventRange, type RangePreset } from './searchAddress';
import { wallInstant } from './searchZone';
import { daysOfRange, rangeOfDays, type DaysPick } from './timeRange';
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

/** The quick ranges' value while a range of days is chosen. */
const DAYS = 'days';

export interface TimeMenuProps {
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
 * (a `Popover`). Days come first: a from-day and a to-day on one calendar, each with an optional
 * time, applied by "Show these days". The presets stay under them, in a `Select`, and apply at once.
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
  const body = useRef<HTMLDivElement>(null);
  const [trigger, setTrigger] = useState<HTMLButtonElement | null>(null);
  const [open, setOpen] = useState(false);
  const close = useCallback(
    (byKeyboard: boolean) => {
      setOpen(false);
      if (byKeyboard) trigger?.focus();
    },
    [trigger],
  );
  useDismiss(open, root, close);
  useEffect(() => {
    if (open) body.current?.focus();
  }, [open]);

  const words = rangeWords(range, zone, t);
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
      {open && (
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
          <div ref={body} tabIndex={-1} className={styles.timeMenuBody}>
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
              options={[
                ...PRESETS.map((value) => ({ value, label: presetWords(value, t) })),
                // A range of days is none of them: the field says so, and it is picked above.
                ...(typeof range === 'string'
                  ? []
                  : [{ value: DAYS, label: t('searchTime.daysAbove'), disabled: true }]),
              ]}
              value={typeof range === 'string' ? range : DAYS}
              onChange={(event) => {
                const value = event.target.value;
                if (value === DAYS) return;
                onChange(value as RangePreset | 'any');
                close(true);
              }}
            />
          </div>
        </Popover>
      )}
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
  const clock = new ZoneClock(zone);
  const [pick, setPick] = useState<DaysPick>(() => {
    const instants = rangeOf(range, now, zone);
    // A preset starts the days from its own: "Last 24 hours" from yesterday to today, whole days.
    const days = daysOfRange(range === 'any' ? { from: now, to: now + 1 } : instants, zone);
    return typeof range === 'string' ? { ...days, fromTime: '', toTime: '' } : days;
  });
  const [edge, setEdge] = useState<Edge>('from');
  const picked = rangeOfDays(pick, zone);
  const skipped = (day: string, time: string) =>
    time !== '' && day !== '' && wallInstant(zone, day, time) === null;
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
          { value: 'from', label: t('searchTime.from', { day: dayWords(pick.fromDay) }) },
          { value: 'to', label: t('searchTime.to', { day: dayWords(pick.toDay) }) },
        ]}
        value={edge}
        onChange={setEdge}
      />
      <DatePicker
        key={edge}
        value={edge === 'from' ? pick.fromDay : pick.toDay}
        today={clock.dateValue(now)}
        onPick={(day) => {
          if (edge === 'from') {
            // The to-day follows a from-day picked after it; the to-day is picked next.
            setPick({ ...pick, fromDay: day, toDay: day > pick.toDay ? day : pick.toDay });
            setEdge('to');
          } else {
            setPick({ ...pick, toDay: day, fromDay: day < pick.fromDay ? day : pick.fromDay });
          }
        }}
      />
      <div className={styles.timeMenuTimes}>
        <TextInput
          label={t('searchTime.startTime')}
          type="time"
          value={pick.fromTime}
          error={skipped(pick.fromDay, pick.fromTime) ? t('searchTime.skipped') : undefined}
          onChange={(event) => {
            setPick({ ...pick, fromTime: event.target.value });
          }}
        />
        <TextInput
          label={t('searchTime.endTime')}
          type="time"
          value={pick.toTime}
          error={skipped(pick.toDay, pick.toTime) ? t('searchTime.skipped') : undefined}
          onChange={(event) => {
            setPick({ ...pick, toTime: event.target.value });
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
  const date = (ms: number) => formatDateWords(ms, { timeZone: zone, year: false });
  const lastMs = pick.toTime === '' ? range.to - 1 : range.to;
  if (pick.fromTime === '' && pick.toTime === '') {
    if (pick.fromDay === pick.toDay) return date(range.from);
    const first = clock.parts(range.from);
    const last = clock.parts(lastMs);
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
