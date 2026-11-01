import {
  createContext,
  useContext,
  useMemo,
  useRef,
  useState,
  type JSX,
  type KeyboardEvent,
  type MouseEvent,
  type ReactNode,
} from 'react';
import { niceMax, runsBetweenGaps, smoothPath, smoothPathWithGaps } from './chartScale';
import { cx } from './cx';
import styles from './TimeChart.module.css';

export interface ChartSeries {
  key: string;
  /** Named in the legend and the crosshair's tooltip: "Recording". */
  label: string;
  /** Which `--color-series-N`; a series keeps its colour on every chart. */
  color: 1 | 2 | 3 | 4 | 5;
  /** One value a step from `startMs`; null is not measured, and nothing is drawn across it. */
  values: readonly (number | null)[];
}

export interface TimeChartProps {
  /** Names the chart for assistive technology: "CPU". */
  label: string;
  /** The time of the first value, in Unix ms. */
  startMs: number;
  /** The time between two values. */
  stepMs: number;
  /** Filled areas on the left scale. */
  areas: readonly ChartSeries[];
  /** Areas are piled on each other (parts of one total) instead of overlapping. */
  stacked?: boolean;
  /** One dashed line on the right-hand scale: a second measure in other units. */
  line?: ChartSeries;
  /** The left scale's unit: "%", "GB", "MB/s". */
  leftUnit: string;
  /** The right scale's unit; none for a count. */
  rightUnit?: string;
  /** How a figure is written; up to three significant digits by default. */
  format?: (v: number) => string;
}

/* The plot's own coordinates; the SVG stretches them to its box, and the text stays HTML. */
const WIDTH = 1000;
const HEIGHT = 100;

const threeDigits = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 3 });

function defaultFormat(value: number): string {
  return threeDigits.format(value);
}

/** A figure and its unit: "6 MB/s", but "20%" (writing.md). */
function withUnit(text: string, unit: string): string {
  if (unit === '' || unit === '%') return `${text}${unit}`;
  return `${text} ${unit}`;
}

function pad(value: number): string {
  return String(value).padStart(2, '0');
}

/** Local time of day: "09:30", with seconds when the steps are shorter than a minute. */
function clock(ms: number, seconds: boolean): string {
  const date = new Date(ms);
  const time = `${pad(date.getHours())}:${pad(date.getMinutes())}`;
  return seconds ? `${time}:${pad(date.getSeconds())}` : time;
}

interface Crosshair {
  timeMs: number | null;
  setTimeMs: (timeMs: number | null) => void;
}

const CrosshairContext = createContext<Crosshair | null>(null);

/**
 * One crosshair for every `TimeChart` inside: hovering or stepping through one chart shows the
 * same moment on all of them. A chart outside it keeps a crosshair of its own.
 */
export function ChartCrosshair({ children }: { children: ReactNode }): JSX.Element {
  const [timeMs, setTimeMs] = useState<number | null>(null);
  const value = useMemo(() => ({ timeMs, setTimeMs }), [timeMs]);
  return <CrosshairContext value={value}>{children}</CrosshairContext>;
}

function useCrosshair(): Crosshair {
  const shared = useContext(CrosshairContext);
  const [timeMs, setTimeMs] = useState<number | null>(null);
  return shared ?? { timeMs, setTimeMs };
}

/**
 * A time chart in hand-written SVG: areas on the left scale, stacked or overlapping, and at
 * most one dashed line on the right scale, with a legend that names the right scale. It fills
 * its container's width at a fixed height. The pointer or Left and Right move a crosshair
 * (shared through `ChartCrosshair`) with a tooltip of every series at that moment; Escape
 * clears it.
 */
export function TimeChart({
  label,
  startMs,
  stepMs,
  areas,
  stacked = false,
  line,
  leftUnit,
  rightUnit = '',
  format = defaultFormat,
}: TimeChartProps): JSX.Element {
  const plotRef = useRef<HTMLDivElement>(null);
  const { timeMs, setTimeMs } = useCrosshair();
  const [focused, setFocused] = useState(false);

  const count = Math.max(0, ...areas.map((s) => s.values.length), line?.values.length ?? 0);
  const x = (i: number) => (count > 1 ? (i / (count - 1)) * WIDTH : WIDTH);

  // The top of each area: on the ones below it when stacked. A gap below is a gap above.
  const tops: (number | null)[][] = [];
  let base: (number | null)[] = Array.from({ length: count }, () => 0);
  for (const series of areas) {
    const top = base.map((under, i) => {
      const value = series.values[i] ?? null;
      if (value === null || under === null) return null;
      return (stacked ? under : 0) + value;
    });
    tops.push(top);
    if (stacked) base = top;
  }
  const measured = (values: readonly (number | null)[]) =>
    values.filter((v): v is number => v !== null && Number.isFinite(v));
  const leftMax = niceMax(Math.max(0, ...tops.flatMap(measured)));
  const rightMax = niceMax(Math.max(0, ...measured(line?.values ?? [])));
  const yLeft = (v: number) => HEIGHT - (v / leftMax) * HEIGHT;
  const yRight = (v: number) => HEIGHT - (v / rightMax) * HEIGHT;

  const areaPaths = areas.map((series, k) => {
    const top = tops[k] ?? [];
    const under = stacked && k > 0 ? (tops[k - 1] ?? []) : null;
    const runs = runsBetweenGaps(top.map((v, i) => [i, v] as const));
    const fill = runs
      .map((run) => {
        const upper = run.map(([i, v]): [number, number] => [x(i), yLeft(v)]);
        const lower = run.map(([i]): [number, number] => [x(i), yLeft(under?.[i] ?? 0)]).reverse();
        return `${smoothPath(upper)} ${smoothPath(lower).replace(/^M/, 'L')} Z`;
      })
      .join(' ');
    const edge = smoothPathWithGaps(
      top.map((v, i) => [x(i), v === null ? null : yLeft(v)] as const),
    );
    return { series, fill, edge };
  });
  const linePath = line
    ? smoothPathWithGaps(line.values.map((v, i) => [x(i), v === null ? null : yRight(v)] as const))
    : '';

  const index = timeMs === null || count === 0 ? null : Math.round((timeMs - startMs) / stepMs);
  const shown = index !== null && index >= 0 && index < count ? index : null;
  const seconds = stepMs < 60_000;

  function moveTo(i: number) {
    setTimeMs(startMs + Math.max(0, Math.min(count - 1, i)) * stepMs);
  }

  function onMouseMove(event: MouseEvent<HTMLDivElement>) {
    const box = plotRef.current?.getBoundingClientRect();
    if (!box || box.width <= 0 || count === 0) return;
    const share = (event.clientX - box.left) / box.width;
    moveTo(Math.round(share * (count - 1)));
  }

  function onKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      if (count === 0) return;
      event.preventDefault();
      // The first step lands on the newest moment; the next ones move from there.
      if (shown === null) moveTo(count - 1);
      else moveTo(shown + (event.key === 'ArrowLeft' ? -1 : 1));
    } else if (event.key === 'Escape' && timeMs !== null) {
      event.preventDefault();
      event.stopPropagation();
      setTimeMs(null);
    }
  }

  const value = (series: ChartSeries, unit: string, i: number) => {
    const v = series.values[i] ?? null;
    return v === null ? 'Not measured yet' : withUnit(format(v), unit);
  };
  const tipRows =
    shown === null
      ? []
      : [
          ...areas.map((series) => ({
            series,
            dashed: false,
            text: value(series, leftUnit, shown),
          })),
          ...(line ? [{ series: line, dashed: true, text: value(line, rightUnit, shown) }] : []),
        ];
  const tipTime = shown === null ? '' : clock(startMs + shown * stepMs, seconds);
  const crossX = shown === null ? 0 : x(shown);
  const crossShare = (crossX / WIDTH) * 100;

  const endMs = startMs + Math.max(0, count - 1) * stepMs;
  const scale = (max: number, unit: string) =>
    [max, max / 2, 0].map((v) => withUnit(format(v), unit));

  return (
    <div className={cx(styles.timeChart, stacked && styles.stacked)}>
      {/* eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- a named picture the keyboard steps through: Left, Right, Escape */}
      <div
        role="img"
        aria-label={label}
        // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- the chart takes the keyboard's crosshair
        tabIndex={0}
        className={styles.chart}
        onKeyDown={onKeyDown}
        onFocus={() => {
          setFocused(true);
        }}
        onBlur={() => {
          setFocused(false);
        }}
      >
        <div className={styles.axisLeft}>
          {scale(leftMax, leftUnit).map((text, i) => (
            <span key={i}>{text}</span>
          ))}
        </div>
        <div
          ref={plotRef}
          className={styles.plot}
          onMouseMove={onMouseMove}
          onMouseLeave={() => {
            setTimeMs(null);
          }}
        >
          <svg
            className={styles.svg}
            viewBox={`0 0 ${WIDTH} ${HEIGHT}`}
            preserveAspectRatio="none"
            aria-hidden="true"
            focusable="false"
          >
            {[0, HEIGHT / 2, HEIGHT].map((y) => (
              <line
                key={y}
                className={styles.grid}
                x1={0}
                x2={WIDTH}
                y1={y}
                y2={y}
                vectorEffect="non-scaling-stroke"
              />
            ))}
            {areaPaths.map(({ series, fill, edge }) => (
              <g key={series.key} className={styles[`s${series.color}`]}>
                <path className={styles.area} d={fill} />
                <path className={styles.edge} d={edge} vectorEffect="non-scaling-stroke" />
              </g>
            ))}
            {line && (
              <path
                className={cx(styles.line, styles[`s${line.color}`])}
                d={linePath}
                strokeDasharray="4 3"
                vectorEffect="non-scaling-stroke"
              />
            )}
            {shown !== null && (
              <line
                className={styles.crosshair}
                x1={crossX}
                x2={crossX}
                y1={0}
                y2={HEIGHT}
                vectorEffect="non-scaling-stroke"
              />
            )}
          </svg>
          {shown !== null && (
            <div
              className={cx(styles.tooltip, crossShare > 50 && styles.flip)}
              style={{ left: `${crossShare}%` }}
            >
              <div className={styles.tipTime}>{tipTime}</div>
              {tipRows.map(({ series, dashed, text }) => (
                <div key={series.key} className={styles.row}>
                  <span
                    className={cx(dashed ? styles.dash : styles.dot, styles[`s${series.color}`])}
                  />
                  <span className={styles.name}>{series.label}</span>
                  <span className={styles.value}>{text}</span>
                </div>
              ))}
            </div>
          )}
        </div>
        <div className={styles.axisRight}>
          {line && scale(rightMax, rightUnit).map((text, i) => <span key={i}>{text}</span>)}
        </div>
        <div className={styles.axisTime}>
          {count > 0 && (
            <>
              <span>{clock(startMs, false)}</span>
              <span>{clock((startMs + endMs) / 2, false)}</span>
              <span>{clock(endMs, false)}</span>
            </>
          )}
        </div>
      </div>
      {/* Read out what the tooltip shows while the chart has the keyboard. */}
      <div className="sr-only" aria-live="polite">
        {focused && shown !== null
          ? `${tipTime}: ${tipRows.map((r) => `${r.series.label} ${r.text}`).join(', ')}`
          : ''}
      </div>
      <ul className={styles.legend}>
        {areas.map((series) => (
          <li key={series.key} className={styles.legendItem}>
            <span className={cx(styles.dot, styles[`s${series.color}`])} />
            {series.label}
          </li>
        ))}
        {line && (
          <li className={cx(styles.legendItem, styles.legendRight)}>
            <span className={cx(styles.dash, styles[`s${line.color}`])} />
            {line.label}
            <span className={styles.scaleTag}>right scale</span>
          </li>
        )}
      </ul>
    </div>
  );
}
