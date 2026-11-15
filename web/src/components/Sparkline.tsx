import type { JSX } from 'react';
import { cx } from './cx';
import styles from './Sparkline.module.css';

export interface SparklineProps {
  /** What it draws, read out with `summary`: "Load over the last 24 hours". */
  label: string;
  /** The points, oldest first; null is not measured (a gap). */
  values: readonly (number | null)[];
  /** The words read out instead of the picture: the latest value, or "Not measured yet". */
  summary: string;
  /** The series colour, as a time chart's (`--color-series-N`). */
  color?: 1 | 2 | 3 | 4 | 5;
  /** The top of its scale; the largest value (at least 1) by default, so a quiet day reads quiet. */
  max?: number;
}

/** The runs of measured points between gaps, as [index, value] pairs. */
function runs(values: readonly (number | null)[]): [number, number][][] {
  const all: [number, number][][] = [];
  let run: [number, number][] = [];
  values.forEach((value, i) => {
    if (value === null || !Number.isFinite(value)) {
      if (run.length > 0) all.push(run);
      run = [];
      return;
    }
    run.push([i, Math.max(0, value)]);
  });
  if (run.length > 0) all.push(run);
  return all;
}

/**
 * One figure over a span in the space of a line: a filled area from zero, no scale, no axis, no
 * crosshair. For a row or a card that needs the shape of a day at a glance next to its figures;
 * the numbers stay in words beside it, and a reading wants a `TimeChart`. A gap is a point not
 * measured, never a zero. The picture is the words' (`role="img"` named by label and summary).
 */
export function Sparkline({ label, values, summary, color = 1, max }: SparklineProps): JSX.Element {
  const top = Math.max(
    max ?? 0,
    1,
    ...values.filter((v): v is number => v !== null && Number.isFinite(v)),
  );
  const width = Math.max(1, values.length - 1);
  const y = (value: number) => 1 - Math.min(value, top) / top;
  return (
    <svg
      className={cx(styles.sparkline, styles[`sparklineSeries${String(color)}`])}
      viewBox={`0 0 ${String(width)} 1`}
      preserveAspectRatio="none"
      role="img"
      aria-label={`${label}: ${summary}`}
    >
      {runs(values).map((run) => {
        const first = run[0];
        const last = run[run.length - 1];
        if (!first || !last) return null;
        if (run.length === 1) {
          return (
            <line
              key={first[0]}
              className={styles.sparklineDot}
              x1={first[0]}
              x2={first[0]}
              y1={y(first[1])}
              y2={1}
            />
          );
        }
        const line = run.map(([x, v]) => `${String(x)},${String(y(v))}`).join(' L');
        return (
          <g key={first[0]}>
            <path
              className={styles.sparklineArea}
              d={`M${String(first[0])},1 L${line} L${String(last[0])},1 Z`}
            />
            <path className={styles.sparklineEdge} d={`M${line}`} />
          </g>
        );
      })}
    </svg>
  );
}
