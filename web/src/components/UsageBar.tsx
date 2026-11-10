import {
  useEffect,
  useId,
  useRef,
  useState,
  type CSSProperties,
  type FocusEvent,
  type ReactNode,
} from 'react';
import { cx } from './cx';
import { Popover } from './Popover';
import styles from './UsageBar.module.css';

export interface UsageSegment {
  key: string;
  label: string;
  value: number;
  /** A colour token for the segment and its legend dot, such as `var(--color-usage-recordings)`. */
  color: string;
  /** Drawn hatched: space that is there but kept free on purpose. */
  hatched?: boolean;
  /** More about the segment, read out with the bar's name and shown in the popover under its figure: a camera's high and low split. */
  detail?: string;
  /**
   * Drawn striped in its colour: event footage an event mode keeps, of high or low
   * quality (the stripes lean one way or the other). The label names it too: never colour alone.
   */
  events?: 'high' | 'low';
  /**
   * Parts drawn side by side inside the segment, with no gap, under its one legend entry: a
   * camera's regular footage and its event footage. Their values add up to the segment's.
   */
  parts?: readonly UsagePart[];
}

/** One part of a segment, in the segment's colour. */
export interface UsagePart {
  key: string;
  value: number;
  /** Striped, as a segment's `events`. */
  events?: 'high' | 'low';
}

export interface UsageBarProps {
  /** Names the bar: "Recordings volume". */
  label: string;
  segments: readonly UsageSegment[];
  /** A line across the bar at this value, with its own legend entry: the space limit. */
  marker?: { value: number; label: string };
  /** How a value is written in the legend and the popover: "1.2 TB". */
  format: (value: number) => string;
  /** Shown at the right end of the legend line: "Oldest recording: 7 hours ago". */
  legendEnd?: ReactNode;
  /**
   * Facts in the legend with no area on the bar, after the marker: a part of what the segments
   * already hold ("Cases only: 4.2 GB"). They have no dot, for nothing on the bar is theirs.
   */
  notes?: readonly { key: string; label: string; value: number }[];
  /**
   * What the popover shows under its title in place of the segments' list: the storage bar's
   * table of cameras. It may hold a control (a line that goes to the whole list).
   */
  popover?: ReactNode;
  className?: string;
}

export interface BudgetMeterProps {
  /** Names the meter: "This hour's analysis". */
  label: string;
  /** The line over the bar: the budget's span ("This hour", "Tonight, 01:00 to 06:00"). */
  title: string;
  /** A line under the legend: what the budget holds now and until when. Nothing when it holds nothing. */
  note?: ReactNode;
  /** What was spent; it may pass the cap (work the cap never holds, such as alerts). */
  used: number;
  /** The budget. */
  cap: number;
  /** How a value is written: "10 min". */
  format: (value: number) => string;
  /** The legend's words: Used, Left, Over the cap, and the cap's line. */
  words: { used: string; left: string; over: string; cap: string };
}

/**
 * A budget meter (1f Task 19, design-system `patterns/settings.md`): a `UsageBar` of what was spent
 * and what is left of a budget, both in its unit. Spent past the budget, the part over it is its
 * own warning segment and a line marks the budget, so an overrun is never hidden as a full bar.
 */
export function BudgetMeter({ label, title, note, used, cap, format, words }: BudgetMeterProps) {
  const spent = Math.max(0, used);
  const budget = Math.max(0, cap);
  const over = spent > budget;
  const segments: UsageSegment[] = [
    {
      key: 'used',
      label: words.used,
      value: Math.min(spent, budget),
      color: 'var(--color-usage-recordings)',
    },
    over
      ? {
          key: 'over',
          label: words.over,
          value: spent - budget,
          color: 'var(--color-status-warning)',
        }
      : { key: 'left', label: words.left, value: budget - spent, color: 'var(--color-usage-free)' },
  ];
  return (
    <div className={styles.meter}>
      <div className={styles.meterTitle}>{title}</div>
      <UsageBar
        label={label}
        segments={segments}
        marker={over ? { value: budget, label: words.cap } : undefined}
        format={format}
      />
      {note !== undefined && <p className={styles.meterNote}>{note}</p>}
    </div>
  );
}

/** How long the popover stays after the pointer leaves, so it can cross to the popover (WCAG 1.4.13). */
const CLOSE_DELAY_MS = 200;

function eventsClass(events: 'high' | 'low' | undefined): string | undefined {
  return events === 'high'
    ? styles.usageEventsHigh
    : events === 'low'
      ? styles.usageEventsLow
      : undefined;
}

/** The dot of a segment: its colour, hatched or striped as the segment is. */
export function UsageDot({
  color,
  hatched,
  events,
}: Pick<UsageSegment, 'color' | 'hatched' | 'events'>) {
  return (
    <span
      data-swatch=""
      className={cx(styles.dot, hatched && styles.hatched, eventsClass(events))}
      style={{ '--segment': color } as CSSProperties}
    />
  );
}

/**
 * A full-width bar of segments in order (recordings, free, beyond the limit), a legend of
 * coloured dots with each name and figure under it, and, while the bar is hovered or focused, a
 * popover with the same breakdown (or the caller's `popover`). The bar is a button (one tab stop)
 * whose name says the whole breakdown; it opens the popover on focus and toggles it on a press.
 * The popover is placed at the page's top level (`Popover`), so it never leaves the screen; it
 * takes the pointer, and stays a moment after the pointer leaves so the pointer can reach it.
 */
export function UsageBar({
  label,
  segments,
  marker,
  format,
  legendEnd,
  notes = [],
  popover,
  className,
}: UsageBarProps) {
  const popoverId = useId();
  const [open, setOpen] = useState(false);
  const [anchor, setAnchor] = useState<HTMLButtonElement | null>(null);
  const leaveTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const total = segments.reduce((sum, segment) => sum + Math.max(0, segment.value), 0);
  const share = (value: number) => (total > 0 ? (Math.max(0, value) / total) * 100 : 0);
  const entries = [
    ...segments.map(
      (segment) =>
        `${segment.label} ${format(segment.value)}${segment.detail ? ` (${segment.detail})` : ''}`,
    ),
    ...(marker ? [`${marker.label} ${format(marker.value)}`] : []),
  ];

  useEffect(
    () => () => {
      clearTimeout(leaveTimer.current);
    },
    [],
  );

  /** Focus that leaves for something outside the bar and its popover closes it. */
  const closeOnLeave = (event: FocusEvent) => {
    const next = event.relatedTarget;
    if (next instanceof Node && document.getElementById(popoverId)?.contains(next)) return;
    if (next === anchor) return;
    setOpen(false);
  };

  return (
    <div className={cx(styles.usage, className)}>
      {/* Pointer events only show the popover; the bar's name already carries its content. React
          passes them through the portal, so the open popover counts as inside. */}
      <div
        className={styles.barWrap}
        onMouseEnter={() => {
          clearTimeout(leaveTimer.current);
          setOpen(true);
        }}
        onMouseLeave={() => {
          clearTimeout(leaveTimer.current);
          leaveTimer.current = setTimeout(() => {
            setOpen(false);
          }, CLOSE_DELAY_MS);
        }}
      >
        <button
          ref={setAnchor}
          type="button"
          aria-label={`${label}: ${entries.join(', ')}`}
          aria-expanded={open}
          aria-controls={popoverId}
          className={styles.bar}
          onClick={() => {
            setOpen((was) => !was);
          }}
          onFocus={() => {
            setOpen(true);
          }}
          onBlur={closeOnLeave}
          onKeyDown={(event) => {
            if (event.key === 'Escape' && open) {
              // Closes the popover only: the view around it stays.
              event.preventDefault();
              event.stopPropagation();
              setOpen(false);
            }
          }}
        >
          {segments.map((segment) => (
            <span
              key={segment.key}
              className={cx(
                styles.segment,
                segment.hatched && styles.hatched,
                eventsClass(segment.events),
              )}
              style={
                { width: `${share(segment.value)}%`, '--segment': segment.color } as CSSProperties
              }
            >
              {segment.parts?.map((part) => (
                <span
                  key={part.key}
                  className={cx(styles.usagePart, eventsClass(part.events))}
                  style={{
                    width: `${segment.value > 0 ? (Math.max(0, part.value) / segment.value) * 100 : 0}%`,
                  }}
                />
              ))}
            </span>
          ))}
          {marker && total > 0 && (
            <span
              className={styles.marker}
              data-overlay=""
              style={{ left: `${share(marker.value)}%` }}
            />
          )}
        </button>
        {open && (
          <Popover
            anchor={anchor}
            id={popoverId}
            placement="bottom"
            className={styles.popover}
            data-open=""
            onBlur={closeOnLeave}
            onKeyDown={(event) => {
              if (event.key === 'Escape') {
                event.stopPropagation();
                setOpen(false);
                anchor?.focus();
              }
            }}
          >
            <div className={styles.popoverTitle} aria-hidden="true">
              {label}
            </div>
            {popover ?? (
              <div className={styles.popoverList} aria-hidden="true">
                {segments.map((segment) => (
                  <div key={segment.key} className={styles.popoverRow}>
                    <UsageDot {...segment} />
                    <span>{segment.label}</span>
                    <span className={styles.figure}>{format(segment.value)}</span>
                    {segment.detail && <span className={styles.detail}>{segment.detail}</span>}
                  </div>
                ))}
                {marker && (
                  <div className={styles.popoverRow}>
                    <span className={styles.markerKey} />
                    <span>{marker.label}</span>
                    <span className={styles.figure}>{format(marker.value)}</span>
                  </div>
                )}
              </div>
            )}
          </Popover>
        )}
      </div>
      <ul className={styles.legend} aria-hidden="true">
        {segments.map((segment) => (
          <li key={segment.key}>
            <UsageDot {...segment} />
            {segment.label}: {format(segment.value)}
          </li>
        ))}
        {marker && (
          <li>
            <span className={styles.markerKey} />
            {marker.label}: {format(marker.value)}
          </li>
        )}
        {notes.map((note) => (
          <li key={note.key}>
            {note.label}: {format(note.value)}
          </li>
        ))}
        {legendEnd && <li className={styles.legendEnd}>{legendEnd}</li>}
      </ul>
    </div>
  );
}
