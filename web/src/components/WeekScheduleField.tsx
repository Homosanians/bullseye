import { useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import type { WeekSchedule } from '../api/types';
import { cx } from './cx';
import styles from './WeekScheduleField.module.css';

const DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];
const HOURS = Array.from({ length: 24 }, (_, hour) => hour);
/** The hours written over the grid; the others are only cells. */
const MARKED_HOURS = new Set([0, 6, 12, 18]);

/** A whole week, every hour on: where a custom schedule starts. */
export const ALL_WEEK: WeekSchedule = DAYS.map(() => '1'.repeat(24));

const hourText = (hour: number) => `${String(hour).padStart(2, '0')}:00`;

const isOn = (value: WeekSchedule, day: number, hour: number) => value[day]?.[hour] === '1';

function paint(value: WeekSchedule, day: number, hour: number, on: boolean): WeekSchedule {
  if (isOn(value, day, hour) === on) return value;
  return value.map((hours, at) =>
    at === day ? `${hours.slice(0, hour)}${on ? '1' : '0'}${hours.slice(hour + 1)}` : hours,
  );
}

export interface WeekScheduleFieldProps {
  /** 7 days, Monday first, of 24 hours each, in the box's time zone. */
  value: WeekSchedule;
  onChange: (value: WeekSchedule) => void;
  describedBy?: string;
  /** Marks the grid as refused: a save that failed and put the hours back. */
  invalid?: boolean;
}

/**
 * The hours of a week an alert rule alerts: days as rows, hours as columns. A tap turns an hour
 * on or off and a drag paints the hours it passes the same way (a finger or a mouse). From the
 * keyboard it is one stop: the arrow keys move, Home and End go to the day's ends, and Space or
 * Enter turns the hour on or off. An hour that is on is filled and one that is off is an outline,
 * so the two differ by more than colour.
 */
export function WeekScheduleField({
  value,
  onChange,
  describedBy,
  invalid = false,
}: WeekScheduleFieldProps) {
  const grid = useRef<HTMLDivElement>(null);
  const painting = useRef<{ pointerId: number; on: boolean; value: WeekSchedule } | null>(null);
  const [focus, setFocus] = useState({ day: 0, hour: 0 });

  const cellAt = (x: number, y: number) => {
    const element = document.elementFromPoint(x, y)?.closest<HTMLElement>('[data-day]');
    if (!element || !grid.current?.contains(element)) return null;
    return { day: Number(element.dataset.day), hour: Number(element.dataset.hour) };
  };

  const down = (event: PointerEvent<HTMLDivElement>) => {
    if (event.button !== 0) return;
    const target = (event.target as HTMLElement).closest<HTMLElement>('[data-day]');
    if (!target) return;
    event.preventDefault();
    const day = Number(target.dataset.day);
    const hour = Number(target.dataset.hour);
    const on = !isOn(value, day, hour);
    const next = paint(value, day, hour, on);
    event.currentTarget.setPointerCapture(event.pointerId);
    painting.current = { pointerId: event.pointerId, on, value: next };
    setFocus({ day, hour });
    target.focus();
    onChange(next);
  };

  const move = (event: PointerEvent<HTMLDivElement>) => {
    const now = painting.current;
    if (now?.pointerId !== event.pointerId) return;
    const cell = cellAt(event.clientX, event.clientY);
    if (!cell) return;
    const next = paint(now.value, cell.day, cell.hour, now.on);
    if (next === now.value) return;
    now.value = next;
    onChange(next);
  };

  const end = () => {
    painting.current = null;
  };

  const key = (event: KeyboardEvent<HTMLDivElement>) => {
    const { day, hour } = focus;
    const moves: Record<string, { day: number; hour: number }> = {
      ArrowLeft: { day, hour: Math.max(0, hour - 1) },
      ArrowRight: { day, hour: Math.min(23, hour + 1) },
      ArrowUp: { day: Math.max(0, day - 1), hour },
      ArrowDown: { day: Math.min(6, day + 1), hour },
      Home: { day, hour: 0 },
      End: { day, hour: 23 },
    };
    const to = moves[event.key];
    if (to) {
      event.preventDefault();
      setFocus(to);
      grid.current
        ?.querySelector<HTMLElement>(
          `[data-day="${String(to.day)}"][data-hour="${String(to.hour)}"]`,
        )
        ?.focus();
      return;
    }
    if (event.key === ' ' || event.key === 'Enter') {
      event.preventDefault();
      onChange(paint(value, day, hour, !isOn(value, day, hour)));
    }
  };

  return (
    <div
      ref={grid}
      role="grid"
      aria-label="Hours of the week"
      aria-describedby={describedBy}
      // One stop for the keyboard is the focused hour's own; the grid takes a focus only by script.
      tabIndex={-1}
      data-invalid={invalid ? true : undefined}
      className={cx(styles.weekGrid, invalid && styles.invalid)}
      onPointerDown={down}
      onPointerMove={move}
      onPointerUp={end}
      onPointerCancel={end}
      onKeyDown={key}
    >
      <div className={styles.weekHours} aria-hidden="true">
        <span />
        {HOURS.map((hour) => (
          <span key={hour}>{MARKED_HOURS.has(hour) ? String(hour) : ''}</span>
        ))}
      </div>
      {DAYS.map((name, day) => (
        <div key={name} role="row" className={styles.weekDay}>
          <span role="rowheader" aria-label={name} className={styles.weekDayName}>
            {name.slice(0, 3)}
          </span>
          {HOURS.map((hour) => {
            const on = isOn(value, day, hour);
            return (
              <div
                key={hour}
                role="gridcell"
                aria-label={`${name} ${hourText(hour)}`}
                aria-selected={on}
                tabIndex={focus.day === day && focus.hour === hour ? 0 : -1}
                data-day={day}
                data-hour={hour}
                className={cx(styles.weekHour, on && styles.weekHourOn)}
              />
            );
          })}
        </div>
      ))}
    </div>
  );
}
