import type { ReactNode, Ref } from 'react';
import styles from './ChartTooltip.module.css';

export interface ChartTooltipRow {
  key: string;
  /** What the value is: a series' name, a lane's state; it may wrap. */
  name: string;
  /** The value: it never wraps. */
  value: string;
  /** A series' dot or dash before its name, in its colour. */
  mark?: ReactNode;
}

export interface ChartTooltipProps {
  /** Its first, muted line: the moment, or what the rows are about ("Person, Track 1"). */
  heading: string;
  /** A row per value. */
  rows?: readonly ChartTooltipRow[];
  /**
   * The one-fact form, in place of rows: a single line under the heading, in the text colour ("4 d, since Nov 25").
   * For a drawn thing that says one figure, never a sentence.
   */
  line?: string;
  /** For `aria-describedby` on what has the keyboard. */
  id?: string;
  ref?: Ref<HTMLDivElement>;
}

/**
 * A chart's tooltip (patterns/system.md "Tooltip"): a popover inside the chart's box, a muted first
 * line, then a row per value, or one line for a single fact. It is never wider than the box: a long
 * name wraps, a value never does. The chart places it: absolutely, its left set beside the moment by
 * `tooltipLeft`. It never takes the pointer.
 */
export function ChartTooltip({ heading, rows = [], line, id, ref }: ChartTooltipProps) {
  return (
    <div ref={ref} id={id} role="tooltip" className={styles.tooltip}>
      <div className={styles.tipTime}>{heading}</div>
      {line !== undefined && <div className={styles.line}>{line}</div>}
      {rows.map((row) => (
        <div key={row.key} className={styles.row}>
          {row.mark}
          <span className={styles.name}>{row.name}</span>
          <span className={styles.value}>{row.value}</span>
        </div>
      ))}
    </div>
  );
}
