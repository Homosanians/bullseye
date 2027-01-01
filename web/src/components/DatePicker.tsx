import { ChevronDown, ChevronLeft, ChevronRight } from 'lucide-react';
import {
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { BottomSheet } from './BottomSheet';
import { Button } from './Button';
import {
  addDays,
  addMonths,
  compareDates,
  daysInMonth,
  firstDayOfWeek,
  formatDate,
  monthGrid,
  parseDate,
  weekdayOf,
} from './calendar';
import styles from './DatePicker.module.css';
import { Icon } from './Icon';
import { PHONE_QUERY, useMediaQuery } from './useMediaQuery';
import { useFocusTrap } from './useFocusTrap';

export interface DatePickerProps {
  /** The picked day (`2026-10-13`), or null when there is none. */
  value: string | null;
  /** Today in the zone the days are told in: the days after it cannot be picked. */
  today: string;
  /** Whether there is anything to see on a day. A day without is dimmed, and can still be picked. Unknown: leave out. */
  hasFootage?: (day: string) => boolean;
  /** A day was picked, or Today was. */
  onPick: (day: string) => void;
  /** Clear: shown only when given. */
  onClear?: () => void;
  locale?: string;
  /** The weekday the week starts on, 0 for Sunday. Default: the locale's. */
  firstDay?: number;
  /** What a pick sets, before the month in the grid's name ("Pick the first day, November 2026"). */
  label?: string;
  /** A range being picked: the days between its ends are marked, and say so. */
  span?: { from: string; to: string };
  /**
   * Moves the focus to the day that holds it when it changes (and on mount when above 0): a picker
   * whose `value` moves to another day (the range's other end) keeps the keyboard in the grid.
   */
  focusRequest?: number;
}

/**
 * A month calendar for picking one day (WAI-ARIA date picker dialog, without the dialog: the
 * popover or the sheet around it holds that). Arrows move by a day or a week, Page Up and Page
 * Down by a month, Home and End to the ends of the week. The month and year button opens a
 * chooser of months. The days after today are disabled.
 */
export function DatePicker({
  value,
  today,
  hasFootage,
  onPick,
  onClear,
  locale = 'en-US',
  firstDay: givenFirstDay,
  label,
  span,
  focusRequest = 0,
}: DatePickerProps) {
  const firstDay = givenFirstDay ?? firstDayOfWeek(locale);
  const start = value !== null && compareDates(value, today) <= 0 ? value : today;
  const [focus, setFocus] = useState(start);
  const [view, setView] = useState(() => {
    const { year, month } = parseDate(start);
    return { year, month };
  });
  /** The year the chooser of months shows, or null while the days are shown. */
  const [chooser, setChooser] = useState<number | null>(null);
  const grid = useRef<HTMLTableElement>(null);
  const pendingFocus = useRef(false);
  /** The month of the chooser that has the focus (the others are out of the Tab order). */
  const [monthFocus, setMonthFocus] = useState(1);
  const monthPending = useRef(false);
  const monthsBox = useRef<HTMLDivElement>(null);
  const previousButton = useRef<HTMLButtonElement>(null);

  // A new value (the other end of a range) brings its month and its day into the Tab order.
  const [shownValue, setShownValue] = useState(value);
  if (value !== shownValue) {
    setShownValue(value);
    if (value !== null) {
      const next = compareDates(value, today) > 0 ? today : value;
      setFocus(next);
      const { year, month } = parseDate(next);
      setView({ year, month });
    }
  }
  useEffect(() => {
    if (focusRequest <= 0) return;
    grid.current?.querySelector<HTMLElement>(`[data-date="${focus}"]`)?.focus();
    // Only a new request moves the focus.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [focusRequest]);

  const todayParts = parseDate(today);
  const atLastMonth =
    view.year > todayParts.year ||
    (view.year === todayParts.year && view.month >= todayParts.month);

  const monthName = useMemo(
    () => new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric', timeZone: 'UTC' }),
    [locale],
  );
  const shortMonth = useMemo(
    () => new Intl.DateTimeFormat(locale, { month: 'short', timeZone: 'UTC' }),
    [locale],
  );
  const fullDate = useMemo(
    () => new Intl.DateTimeFormat(locale, { dateStyle: 'full', timeZone: 'UTC' }),
    [locale],
  );
  const weekdays = useMemo(() => {
    const long = new Intl.DateTimeFormat(locale, { weekday: 'long', timeZone: 'UTC' });
    const short = new Intl.DateTimeFormat(locale, { weekday: 'short', timeZone: 'UTC' });
    // 2026-10-11 is a Sunday.
    const moments = Array.from({ length: 7 }, (_, index) =>
      Date.parse(`${addDays('2026-10-11', (firstDay + index) % 7)}T00:00:00Z`),
    );
    // Two letters of the short name (Su, Mo) where those tell the seven days apart, else the short name.
    const two = moments.map((at) => short.format(at).slice(0, 2));
    const distinct = new Set(two).size === 7;
    return moments.map((at, index) => ({
      name: long.format(at),
      initial: distinct ? (two[index] ?? '') : short.format(at),
    }));
  }, [locale, firstDay]);

  const days = useMemo(() => monthGrid(view.year, view.month, firstDay), [view, firstDay]);
  const dateOf = (date: string) => fullDate.format(Date.parse(`${date}T00:00:00Z`));
  const monthTitle = monthName.format(Date.UTC(view.year, view.month - 1, 1));

  // The chooser opened, or a key moved in it: the focus follows to the month.
  useLayoutEffect(() => {
    if (!monthPending.current || chooser === null) return;
    monthPending.current = false;
    monthsBox.current?.querySelector<HTMLElement>(`[data-month="${String(monthFocus)}"]`)?.focus();
  });

  // After a key moved the focus, or the chooser went, the focus follows to the day.
  useLayoutEffect(() => {
    if (!pendingFocus.current || chooser !== null) return;
    pendingFocus.current = false;
    grid.current?.querySelector<HTMLElement>(`[data-date="${focus}"]`)?.focus();
  });

  const goTo = (date: string) => {
    const next = compareDates(date, today) > 0 ? today : date;
    const { year, month } = parseDate(next);
    setFocus(next);
    setView({ year, month });
    pendingFocus.current = true;
  };

  const showMonth = (year: number, month: number) => {
    setView({ year, month });
    // The focus stays on the same day of the month, or on its last.
    const kept = formatDate({
      year,
      month,
      day: Math.min(parseDate(focus).day, daysInMonth(year, month)),
    });
    setFocus(compareDates(kept, today) > 0 ? today : kept);
  };

  /** The last month a chooser of `year` offers. */
  const lastMonthOf = (year: number) => (year === todayParts.year ? todayParts.month : 12);

  /** Moves by a month (or a year in the chooser); true when that leaves nothing further on. */
  const step = (direction: -1 | 1): boolean => {
    if (chooser !== null) {
      const next = chooser + direction;
      if (next > todayParts.year) return true;
      setChooser(next);
      setMonthFocus((was) => Math.min(was, lastMonthOf(next)));
      return next >= todayParts.year;
    }
    const moved = addMonths(formatDate({ year: view.year, month: view.month, day: 1 }), direction);
    const { year, month } = parseDate(moved);
    if (compareDates(moved, today) > 0) return true;
    showMonth(year, month);
    return year > todayParts.year || (year === todayParts.year && month >= todayParts.month);
  };

  const onMonthKey = (event: KeyboardEvent<HTMLDivElement>) => {
    if (chooser === null) return;
    const last = lastMonthOf(chooser);
    let next: number;
    switch (event.key) {
      case 'ArrowLeft':
        next = monthFocus - 1;
        break;
      case 'ArrowRight':
        next = monthFocus + 1;
        break;
      case 'ArrowUp':
        next = monthFocus - 3;
        break;
      case 'ArrowDown':
        next = monthFocus + 3;
        break;
      case 'Home':
        next = 1;
        break;
      case 'End':
        next = last;
        break;
      default:
        return;
    }
    event.preventDefault();
    setMonthFocus(Math.min(last, Math.max(1, next)));
    monthPending.current = true;
  };

  const onGridKey = (event: KeyboardEvent<HTMLTableElement>) => {
    const weekStart = (date: string) => addDays(date, -((weekdayOf(date) - firstDay + 7) % 7));
    let next: string | null = null;
    switch (event.key) {
      case 'ArrowLeft':
        next = addDays(focus, -1);
        break;
      case 'ArrowRight':
        next = addDays(focus, 1);
        break;
      case 'ArrowUp':
        next = addDays(focus, -7);
        break;
      case 'ArrowDown':
        next = addDays(focus, 7);
        break;
      case 'PageUp':
        next = addMonths(focus, event.shiftKey ? -12 : -1);
        break;
      case 'PageDown':
        next = addMonths(focus, event.shiftKey ? 12 : 1);
        break;
      case 'Home':
        next = weekStart(focus);
        break;
      case 'End':
        next = addDays(weekStart(focus), 6);
        break;
      default:
        return;
    }
    event.preventDefault();
    goTo(next);
  };

  return (
    <div className={styles.datePicker}>
      <div className={styles.dateHead}>
        <button
          type="button"
          className={styles.dateMonthButton}
          aria-expanded={chooser !== null}
          aria-label={
            chooser === null ? `${monthTitle}, choose a month` : `${chooser}, choose a month`
          }
          data-trap-skip=""
          onClick={() => {
            if (chooser === null) {
              setChooser(view.year);
              setMonthFocus(view.month);
              monthPending.current = true;
            } else {
              setChooser(null);
              pendingFocus.current = true;
            }
          }}
        >
          <span aria-hidden="true">{chooser === null ? monthTitle : chooser}</span>
          <Icon
            icon={ChevronDown}
            size="xs"
            className={chooser === null ? undefined : styles.dateOpen}
          />
        </button>
        <div className={styles.dateArrows}>
          <button
            ref={previousButton}
            type="button"
            className={styles.dateArrow}
            aria-label={chooser === null ? 'Previous month' : 'Previous year'}
            data-trap-skip=""
            onClick={() => {
              step(-1);
            }}
          >
            <Icon icon={ChevronLeft} size="sm" />
          </button>
          <button
            type="button"
            className={styles.dateArrow}
            aria-label={chooser === null ? 'Next month' : 'Next year'}
            disabled={chooser === null ? atLastMonth : chooser >= todayParts.year}
            data-trap-skip=""
            onClick={() => {
              // The button that has the focus is about to be disabled: the focus goes to its neighbour.
              if (step(1)) previousButton.current?.focus();
            }}
          >
            <Icon icon={ChevronRight} size="sm" />
          </button>
        </div>
      </div>

      {chooser === null ? (
        <table
          ref={grid}
          className={styles.dateGrid}
          role="grid"
          aria-label={label === undefined ? monthTitle : `${label}, ${monthTitle}`}
          onKeyDown={onGridKey}
        >
          <thead>
            <tr>
              {weekdays.map((weekday) => (
                <th
                  key={weekday.name}
                  scope="col"
                  abbr={weekday.name}
                  className={styles.dateWeekday}
                >
                  {weekday.initial}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {Array.from({ length: 6 }, (_, row) => (
              <tr key={days[row * 7]?.value}>
                {days.slice(row * 7, row * 7 + 7).map((day) => {
                  const future = compareDates(day.value, today) > 0;
                  const selected = day.value === value;
                  const empty = !future && hasFootage !== undefined && !hasFootage(day.value);
                  const between =
                    span !== undefined &&
                    compareDates(day.value, span.from) > 0 &&
                    compareDates(day.value, span.to) < 0;
                  const dayLabel = `${dateOf(day.value)}${empty ? ', no footage' : ''}${between ? ', in the range' : ''}`;
                  return (
                    <td
                      key={day.value}
                      role="gridcell"
                      aria-selected={selected}
                      className={styles.dateCell}
                    >
                      <button
                        type="button"
                        className={styles.dateDay}
                        data-date={day.value}
                        data-outside={day.inMonth ? undefined : ''}
                        data-today={day.value === today ? '' : undefined}
                        data-selected={selected ? '' : undefined}
                        data-empty={empty ? '' : undefined}
                        data-between={between ? '' : undefined}
                        aria-label={dayLabel}
                        aria-current={day.value === today ? 'date' : undefined}
                        disabled={future}
                        tabIndex={day.value === focus ? 0 : -1}
                        onClick={() => {
                          onPick(day.value);
                        }}
                        onFocus={() => {
                          if (day.value !== focus) setFocus(day.value);
                        }}
                      >
                        {parseDate(day.value).day}
                      </button>
                    </td>
                  );
                })}
              </tr>
            ))}
          </tbody>
        </table>
      ) : (
        // The keys are the group's: the cells are the buttons that have the focus.
        // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
        <div
          ref={monthsBox}
          className={styles.dateMonths}
          role="group"
          aria-label={`Months of ${chooser}`}
          onKeyDown={onMonthKey}
        >
          {Array.from({ length: 12 }, (_, index) => {
            const month = index + 1;
            const future =
              chooser > todayParts.year ||
              (chooser === todayParts.year && month > todayParts.month);
            const current = chooser === view.year && month === view.month;
            return (
              <button
                key={month}
                type="button"
                className={styles.dateMonthCell}
                aria-pressed={current}
                data-month={month}
                tabIndex={month === monthFocus ? 0 : -1}
                onFocus={() => {
                  setMonthFocus(month);
                }}
                data-today={
                  chooser === todayParts.year && month === todayParts.month ? '' : undefined
                }
                disabled={future}
                aria-label={monthName.format(Date.UTC(chooser, index, 1))}
                onClick={() => {
                  showMonth(chooser, month);
                  setChooser(null);
                  pendingFocus.current = true;
                }}
              >
                {shortMonth.format(Date.UTC(chooser, index, 1))}
              </button>
            );
          })}
        </div>
      )}

      <div className={styles.dateFoot}>
        <Button
          variant="text"
          className={styles.dateFootButton}
          onClick={() => {
            onPick(today);
          }}
        >
          Today
        </Button>
        {onClear && (
          <Button variant="text" className={styles.dateFootButton} onClick={onClear}>
            Clear
          </Button>
        )}
      </div>
    </div>
  );
}

export interface DatePickerPopoverProps extends DatePickerProps {
  /** The calendar button: the popover opens below it, and the focus returns to it. */
  anchor: RefObject<HTMLElement | null>;
  /** Escape, or a press outside. */
  onClose: () => void;
  /** Names the dialog. */
  title?: string;
}

const EDGE_PX = 8;
const GAP_PX = 4;

/**
 * The date picker opened from a button: a popover below it (above where there is no room), or a
 * bottom sheet on the phone. Either way the page behind is inert, the focus stays inside and
 * goes back to the button when it closes.
 */
export function DatePickerPopover({
  anchor,
  onClose,
  title = 'Choose a day',
  ...picker
}: DatePickerPopoverProps) {
  const phone = useMediaQuery(PHONE_QUERY);
  if (phone) {
    return (
      <BottomSheet title={title} onClose={onClose}>
        <DatePicker {...picker} />
      </BottomSheet>
    );
  }
  return <Popover anchor={anchor} onClose={onClose} title={title} picker={picker} />;
}

function Popover({
  anchor,
  onClose,
  title,
  picker,
}: {
  anchor: RefObject<HTMLElement | null>;
  onClose: () => void;
  title: string;
  picker: DatePickerProps;
}) {
  const scrim = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState<{ top: number; left: number } | null>(null);
  useFocusTrap(scrim, panel, { onEscape: onClose });

  useLayoutEffect(() => {
    const button = anchor.current?.getBoundingClientRect();
    const box = panel.current?.getBoundingClientRect();
    if (!button || !box) return;
    const below = button.bottom + GAP_PX;
    const top =
      below + box.height > window.innerHeight && button.top - GAP_PX - box.height >= 0
        ? button.top - GAP_PX - box.height
        : below;
    const left = Math.max(
      EDGE_PX,
      Math.min(button.right - box.width, window.innerWidth - box.width - EDGE_PX),
    );
    setPlace({ top, left });
  }, [anchor]);

  useEffect(() => {
    const keep = () => {
      onClose();
    };
    window.addEventListener('resize', keep);
    return () => {
      window.removeEventListener('resize', keep);
    };
  }, [onClose]);

  return createPortal(
    // The scrim is a pointer shortcut only; Escape does the same for the keyboard.
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions, jsx-a11y/click-events-have-key-events
    <div
      ref={scrim}
      className={styles.dateScrim}
      data-testid="popover-scrim"
      onClick={(event) => {
        if (event.target === event.currentTarget) onClose();
      }}
    >
      <div
        ref={panel}
        role="dialog"
        aria-modal="true"
        aria-label={title}
        tabIndex={-1}
        className={styles.datePopover}
        style={place ?? { top: 0, left: 0, opacity: 0 }}
      >
        <DatePicker {...picker} />
      </div>
    </div>,
    document.body,
  );
}
