import { useId, useState, type CSSProperties, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './UsageBar.module.css';

export interface UsageSegment {
  key: string;
  label: string;
  value: number;
  /** A colour token for the segment and its legend dot, such as `var(--color-usage-recordings)`. */
  color: string;
  /** Drawn hatched: space that is there but kept free on purpose. */
  hatched?: boolean;
  /** More about the segment, read out and shown in the popover under its figure: a camera's high and low split. */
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
  /** Words after the figure in the legend and the bar's name: "events 12 GB (HQ 8 GB, LQ 4 GB)". */
  note?: string;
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
  className?: string;
}

function eventsClass(events: 'high' | 'low' | undefined): string | undefined {
  return events === 'high'
    ? styles.usageEventsHigh
    : events === 'low'
      ? styles.usageEventsLow
      : undefined;
}

/**
 * A full-width bar of segments in order (recordings, free, beyond the limit), a legend of
 * coloured dots and figures under it, and, while the bar is hovered or focused, a popover with
 * the same breakdown. The bar is a button (one tab stop) whose name says the whole breakdown;
 * it opens the popover on focus and toggles it on a press, and the popover repeats it for the eye.
 */
export function UsageBar({ label, segments, marker, format, legendEnd, className }: UsageBarProps) {
  const popoverId = useId();
  const [open, setOpen] = useState(false);
  const total = segments.reduce((sum, segment) => sum + Math.max(0, segment.value), 0);
  const share = (value: number) => (total > 0 ? (Math.max(0, value) / total) * 100 : 0);
  const entries = [
    ...segments.map(
      (segment) =>
        `${segment.label} ${format(segment.value)}${segment.note ? `, ${segment.note}` : ''}${segment.detail ? ` (${segment.detail})` : ''}`,
    ),
    ...(marker ? [`${marker.label} ${format(marker.value)}`] : []),
  ];

  return (
    <div className={cx(styles.usage, className)}>
      {/* Pointer events only show the popover; the bar's name already carries its content. */}
      <div
        className={styles.barWrap}
        onMouseEnter={() => {
          setOpen(true);
        }}
        onMouseLeave={() => {
          setOpen(false);
        }}
      >
        <button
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
          onBlur={() => {
            setOpen(false);
          }}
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
        <div
          id={popoverId}
          aria-hidden="true"
          className={styles.popover}
          data-open={open ? '' : undefined}
        >
          <div className={styles.popoverTitle}>{label}</div>
          {segments.map((segment) => (
            <div key={segment.key} className={styles.popoverRow}>
              <span
                className={cx(
                  styles.dot,
                  segment.hatched && styles.hatched,
                  eventsClass(segment.events),
                )}
                style={{ '--segment': segment.color } as CSSProperties}
              />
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
      </div>
      <ul className={styles.legend} aria-hidden="true">
        {segments.map((segment) => (
          <li key={segment.key}>
            <span
              className={cx(
                styles.dot,
                segment.hatched && styles.hatched,
                eventsClass(segment.events),
              )}
              style={{ '--segment': segment.color } as CSSProperties}
            />
            {segment.label}: {format(segment.value)}
            {segment.note && `, ${segment.note}`}
          </li>
        ))}
        {marker && (
          <li>
            <span className={styles.markerKey} />
            {marker.label}: {format(marker.value)}
          </li>
        )}
        {legendEnd && <li className={styles.legendEnd}>{legendEnd}</li>}
      </ul>
    </div>
  );
}
