import type { JSX } from 'react';
import styles from './CountBars.module.css';

export interface CountBarsProps {
  /** What it draws, read out before `summary`: "Last 24 hours". */
  label: string;
  /** The counts, oldest first, one bar each. */
  values: readonly number[];
  /** The words read out instead of the picture: "Seen 9 times in the last 24 hours". */
  summary: string;
  /** Muted words spread under the bars, first at the left, last at the right ("15:00", "Now"). */
  axis?: readonly string[];
}

/**
 * Counts of something over equal spans, one bar each (a person's sightings an hour over a day): bars
 * from zero, as tall as their share of the largest, no scale. A zero draws no bar, never a sliver
 * that reads as one. For whole counts of separate events; a continuous figure (a load, a rate) is a
 * `Sparkline`. The picture is the words' (`role="img"` named by label and summary); the axis words
 * are part of the picture.
 */
export function CountBars({ label, values, summary, axis = [] }: CountBarsProps): JSX.Element {
  const most = Math.max(1, ...values);
  return (
    <div className={styles.root} role="img" aria-label={`${label}: ${summary}`}>
      <div className={styles.bars}>
        {values.map((value, index) => (
          <span
            // The bars are positions on a fixed span: the index is the key.
            key={index}
            className={styles.bar}
            data-bar=""
            data-zero={value <= 0 || undefined}
            style={{ height: `${String(Math.round((Math.max(0, value) / most) * 100))}%` }}
          />
        ))}
      </div>
      {axis.length > 0 && (
        <div className={styles.axis} aria-hidden="true">
          {axis.map((word) => (
            <span key={word}>{word}</span>
          ))}
        </div>
      )}
    </div>
  );
}
