import type { JSX } from 'react';
import { cx } from './cx';
import styles from './PressureStrip.module.css';

/** Below this share of the time waiting, work flows: a success cell. */
export const PRESSURE_SOME = 8;
/** Above this share of the time waiting, work is held up: a danger cell; between the two, warning. */
export const PRESSURE_HIGH = 25;

export interface PressureStripProps {
  /** Names the resource: "CPU pressure". */
  label: string;
  /** The share of the time work waited, in percent, oldest first; null is not measured. */
  values: readonly (number | null)[];
  /** The latest share, in percent; null is not measured. */
  now: number | null;
}

/** A cell's colour, from the share rounded as the words write it: 7.6 is "8% waiting", a warning. */
function tone(value: number | null): 'missing' | 'low' | 'some' | 'high' {
  if (value === null || !Number.isFinite(value)) return 'missing';
  const shown = Math.round(value);
  if (shown < PRESSURE_SOME) return 'low';
  if (shown <= PRESSURE_HIGH) return 'some';
  return 'high';
}

/**
 * How much of the time work waited on one resource: its name, one cell per reading coloured by
 * how long work waited (success below 8 %, warning to 25 %, danger above; a gap is "not
 * measured"), and the latest share in words. The cells are a picture of the words around them,
 * so assistive technology reads the name and "34% waiting" alone.
 */
export function PressureStrip({ label, values, now }: PressureStripProps): JSX.Element {
  const measured = now !== null && Number.isFinite(now);
  return (
    <div className={styles.pressureStrip}>
      <span className={styles.label}>{label}</span>
      <span className={styles.strip} aria-hidden="true">
        {values.map((value, i) => (
          <span key={i} className={cx(styles.cell, styles[tone(value)])} />
        ))}
      </span>
      <span className={styles.now}>
        {measured ? `${String(Math.round(now))}% waiting` : 'Not measured yet'}
      </span>
    </div>
  );
}
