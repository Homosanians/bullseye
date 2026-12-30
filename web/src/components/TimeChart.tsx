import {
  createContext,
  useContext,
  useEffect,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type JSX,
  type KeyboardEvent,
  type PointerEvent,
  type ReactNode,
} from 'react';
import {
  niceMax,
  runsBetweenGaps,
  smoothPath,
  smoothPathWithGaps,
  tooltipLeft,
} from './chartScale';
import { ChartTooltip } from './ChartTooltip';
import { formatClock, formatDateWords, useBoxFormat, type BoxFormat } from '../time/boxTime';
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
  /** The time formats to write its times in; the server's when left out. */
  timeFormats?: BoxFormat;
}

/* The plot's own coordinates; the SVG stretches them to its box, and the text stays HTML. */
const WIDTH = 1000;
const HEIGHT = 100;

/* Marks every chart, so a tap on any of them is not a tap outside the charts. */
const CHART_ATTRIBUTE = 'data-time-chart';

const threeDigits = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 3 });

function defaultFormat(value: number): string {
  return threeDigits.format(value);
}

/** A figure and its unit: "6 MB/s", but "20%" (writing.md). */
function withUnit(text: string, unit: string): string {
  if (unit === '' || unit === '%') return `${text}${unit}`;
  return `${text} ${unit}`;
}

/*
 * The chart writes its times as the rest of the app does: in the server's zone,
 * on its 12-hour or 24-hour clock, the day in its date order. `undefined` is the formats in
 * force; a caller that holds the formats itself (a specimen in a fixed zone) passes them.
 */
type Formats = BoxFormat | null | undefined;

/** The time of day: "09:30" or "9:30 AM", with seconds when the steps are shorter than a minute. */
function clock(ms: number, seconds: boolean, formats: Formats): string {
  return formatClock(ms, { seconds, format: formats });
}

/** The day in words, in the date order of Settings: "Nov 21" or "21 Nov". */
function day(ms: number, formats: Formats): string {
  return formatDateWords(ms, { year: false, format: formats });
}

const DAY_MS = 24 * 60 * 60_000;

/** Whether a span runs over more than one day in the server's zone: its times alone would not say which. */
function spansDays(startMs: number, endMs: number, formats: Formats): boolean {
  if (endMs - startMs > DAY_MS) return true;
  return (
    formatDateWords(startMs, { format: formats }) !== formatDateWords(endMs, { format: formats })
  );
}

/** A moment on the chart: "09:30" within one day, "Nov 21, 09:30" on a span of several. */
function moment(ms: number, seconds: boolean, withDay: boolean, formats: Formats): string {
  const time = clock(ms, seconds, formats);
  return withDay ? `${day(ms, formats)}, ${time}` : time;
}

/** A tick under the plot: the time, or the day then the time (over it where the chart is narrow). */
function Tick({
  ms,
  withDay,
  formats,
}: {
  ms: number;
  withDay: boolean;
  formats: Formats;
}): JSX.Element {
  if (!withDay) return <span>{clock(ms, false, formats)}</span>;
  return (
    <span className={styles.tick}>
      <span>
        {day(ms, formats)}
        <span className={styles.tickComma}>,</span>
      </span>
      <span>{clock(ms, false, formats)}</span>
    </span>
  );
}

function measured(values: readonly (number | null)[]): number[] {
  return values.filter((v): v is number => v !== null && Number.isFinite(v));
}

/** Nothing is drawn below the plot: a negative reading sits on the floor. */
function floor(value: number | null | undefined): number | null {
  return value === null || value === undefined || !Number.isFinite(value)
    ? null
    : Math.max(0, value);
}

/** A zero-length stroke with round caps: a lone measured point between gaps reads as a dot. */
function dots(runs: readonly [number, number][][]): string {
  return runs
    .filter((run) => run.length === 1)
    .map(([[x, y] = [0, 0]]) => `M${x},${y} h0`)
    .join(' ');
}

interface Geometry {
  count: number;
  leftMax: number;
  /** Null when the line has no measured value: its scale has nothing to say. */
  rightMax: number | null;
  areas: { series: ChartSeries; fill: string; edge: string; dots: string }[];
  line: { path: string; dots: string } | null;
}

/** Everything drawn from the values alone; the crosshair moving does not recompute it. */
function geometry(
  areas: readonly ChartSeries[],
  line: ChartSeries | undefined,
  stacked: boolean,
): Geometry {
  const count = Math.max(0, ...areas.map((s) => s.values.length), line?.values.length ?? 0);
  const x = (i: number) => (count > 1 ? (i / (count - 1)) * WIDTH : WIDTH);

  // The top of each area: on the ones below it when stacked. A gap below is a gap above.
  const tops: (number | null)[][] = [];
  let base: (number | null)[] = Array.from({ length: count }, () => 0);
  for (const series of areas) {
    const top = base.map((under, i) => {
      const value = floor(series.values[i]);
      if (value === null || under === null) return null;
      return (stacked ? under : 0) + value;
    });
    tops.push(top);
    if (stacked) base = top;
  }
  const leftMax = niceMax(Math.max(0, ...tops.flatMap(measured)));
  const lineValues = (line?.values ?? []).map(floor);
  const lineMeasured = measured(lineValues);
  const rightMax = lineMeasured.length > 0 ? niceMax(Math.max(0, ...lineMeasured)) : null;
  const yLeft = (v: number) => HEIGHT - (v / leftMax) * HEIGHT;
  const yRight = (v: number) => HEIGHT - (v / (rightMax ?? 1)) * HEIGHT;

  const areaShapes = areas.map((series, k) => {
    const top = tops[k] ?? [];
    const under = stacked && k > 0 ? (tops[k - 1] ?? []) : null;
    const fill = runsBetweenGaps(top.map((v, i) => [i, v] as const))
      .filter((run) => run.length > 1)
      .map((run) => {
        const upper = run.map(([i, v]): [number, number] => [x(i), yLeft(v)]);
        const lower = run.map(([i]): [number, number] => [x(i), yLeft(under?.[i] ?? 0)]).reverse();
        return `${smoothPath(upper)} ${smoothPath(lower).replace(/^M/, 'L')} Z`;
      })
      .join(' ');
    // Where a stacked area is zero it has no height: a line there would run along the top of the
    // one below and read as its own value. It starts at the moment it rises from and ends where it falls to.
    const flat = (i: number) => (floor(series.values[i]) ?? 0) === 0;
    const points = top.map((v, i) => {
      const hidden = under !== null && flat(i - 1) && flat(i) && flat(i + 1);
      return [x(i), v === null || hidden ? null : yLeft(v)] as const;
    });
    return {
      series,
      fill,
      edge: smoothPathWithGaps(points),
      dots: dots(runsBetweenGaps(points)),
    };
  });
  const linePoints = lineValues.map((v, i) => [x(i), v === null ? null : yRight(v)] as const);
  return {
    count,
    leftMax,
    rightMax,
    areas: areaShapes,
    line: line
      ? { path: smoothPathWithGaps(linePoints), dots: dots(runsBetweenGaps(linePoints)) }
      : null,
  };
}

/**
 * The areas in the order the tooltip lists them at one moment: as they are drawn there, highest first. A stack keeps its
 * own order from the top down, overlapping areas go by their value. An area written as zero has no height, so it comes
 * after the ones that do, and one not measured after those.
 */
function listedAt(
  areas: readonly ChartSeries[],
  stacked: boolean,
  index: number,
  format: (v: number) => string,
): ChartSeries[] {
  const heightOf = (series: ChartSeries) => {
    const value = floor(series.values[index]);
    if (value === null) return -1;
    return format(value) === format(0) ? 0 : value;
  };
  // Every stacked area with a height ranks alike, so the sort, which is stable, keeps the stack's order.
  const rank = (series: ChartSeries) => (stacked ? Math.sign(heightOf(series)) : heightOf(series));
  return (stacked ? [...areas].reverse() : [...areas]).sort((a, b) => rank(b) - rank(a));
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
 * its container's width at a fixed height. The pointer (a mouse, or a finger dragged sideways)
 * or Left and Right move a crosshair (shared through `ChartCrosshair`) with a tooltip of every
 * series at that moment; Escape, leaving the chart or a tap outside the charts clears it.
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
  timeFormats,
}: TimeChartProps): JSX.Element {
  const chartRef = useRef<HTMLDivElement>(null);
  const plotRef = useRef<HTMLDivElement>(null);
  const tipRef = useRef<HTMLDivElement>(null);
  const { timeMs, setTimeMs } = useCrosshair();
  const [focused, setFocused] = useState(false);
  // The times follow the zone, clock and date order in Settings; a change redraws the chart.
  useBoxFormat();

  const shape = useMemo(() => geometry(areas, line, stacked), [areas, line, stacked]);
  const { count, leftMax, rightMax } = shape;

  const index = timeMs === null || count === 0 ? null : Math.round((timeMs - startMs) / stepMs);
  const shown = index !== null && index >= 0 && index < count ? index : null;
  const seconds = stepMs < 60_000;
  const crossX = shown === null ? 0 : count > 1 ? (shown / (count - 1)) * WIDTH : WIDTH;

  // Place the tooltip beside the crosshair, inside the chart's box, once its width is known.
  useLayoutEffect(() => {
    const tip = tipRef.current;
    const chart = chartRef.current?.getBoundingClientRect();
    const plot = plotRef.current?.getBoundingClientRect();
    if (!tip || !chart || !plot) return;
    const x = plot.left - chart.left + (crossX / WIDTH) * plot.width;
    tip.style.left = `${tooltipLeft(x, tip.offsetWidth, chart.width)}px`;
  }, [crossX, shown]);

  // A tap anywhere but on a chart clears the crosshair (a finger has no "leave").
  const active = timeMs !== null;
  useEffect(() => {
    if (!active) return;
    function onDown(event: globalThis.PointerEvent) {
      const target = event.target;
      if (target instanceof Element && target.closest(`[${CHART_ATTRIBUTE}]`)) return;
      setTimeMs(null);
    }
    document.addEventListener('pointerdown', onDown);
    return () => {
      document.removeEventListener('pointerdown', onDown);
    };
  }, [active, setTimeMs]);

  function moveTo(i: number) {
    setTimeMs(startMs + Math.max(0, Math.min(count - 1, i)) * stepMs);
  }

  function track(event: PointerEvent<HTMLDivElement>) {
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
  // The legend keeps one order, so it never jumps: a stack from its top down, overlapping areas as given.
  // The drawing order stays `areas`: the first area is the bottom of the stack.
  const legend = stacked ? [...areas].reverse() : areas;
  const tipRows =
    shown === null
      ? []
      : [
          ...listedAt(areas, stacked, shown, format).map((series) => ({
            series,
            dashed: false,
            text: value(series, leftUnit, shown),
          })),
          ...(line ? [{ series: line, dashed: true, text: value(line, rightUnit, shown) }] : []),
        ];
  const endMs = startMs + Math.max(0, count - 1) * stepMs;
  const withDay = count > 1 && spansDays(startMs, endMs, timeFormats);
  const tipTime =
    shown === null ? '' : moment(startMs + shown * stepMs, seconds, withDay, timeFormats);
  const name = withDay
    ? `${label}, ${moment(startMs, false, true, timeFormats)} to ${moment(endMs, false, true, timeFormats)}`
    : label;
  const scale = (max: number | null, unit: string) =>
    max === null ? ['', '', ''] : [max, max / 2, 0].map((v) => withUnit(format(v), unit));

  return (
    <div className={cx(styles.timeChart, stacked && styles.stacked)} data-time-chart="">
      {/* eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- a named picture the keyboard steps through: Left, Right, Escape */}
      <div
        ref={chartRef}
        role="img"
        aria-label={name}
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
          onPointerDown={track}
          onPointerMove={track}
          onPointerLeave={(event) => {
            // A lifted finger leaves too; its crosshair stays until a tap outside the charts.
            if (event.pointerType !== 'touch') setTimeMs(null);
          }}
          onPointerCancel={() => {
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
            {shape.areas.map(({ series, fill, edge, dots: lone }) => (
              <g key={series.key} className={styles[`s${series.color}`]}>
                <path className={styles.area} d={fill} />
                <path className={styles.edge} d={edge} vectorEffect="non-scaling-stroke" />
                {lone && (
                  <path className={styles.point} d={lone} vectorEffect="non-scaling-stroke" />
                )}
              </g>
            ))}
            {line && shape.line && (
              <g className={styles[`s${line.color}`]}>
                <path
                  className={styles.line}
                  d={shape.line.path}
                  strokeDasharray="4 3"
                  vectorEffect="non-scaling-stroke"
                />
                {shape.line.dots && (
                  <path
                    className={styles.point}
                    d={shape.line.dots}
                    vectorEffect="non-scaling-stroke"
                  />
                )}
              </g>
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
        </div>
        <div className={styles.axisRight}>
          {line && scale(rightMax, rightUnit).map((text, i) => <span key={i}>{text}</span>)}
        </div>
        <div className={cx(styles.axisTime, count === 1 && styles.single)}>
          {count === 1 && <span>{clock(startMs, false, timeFormats)}</span>}
          {count > 1 && (
            <>
              <Tick ms={startMs} withDay={withDay} formats={timeFormats} />
              <Tick ms={(startMs + endMs) / 2} withDay={withDay} formats={timeFormats} />
              <Tick ms={endMs} withDay={withDay} formats={timeFormats} />
            </>
          )}
        </div>
        {shown !== null && (
          <ChartTooltip
            ref={tipRef}
            heading={tipTime}
            rows={tipRows.map(({ series, dashed, text }) => ({
              key: series.key,
              name: series.label,
              value: text,
              mark: (
                <span
                  className={cx(dashed ? styles.dash : styles.dot, styles[`s${series.color}`])}
                />
              ),
            }))}
          />
        )}
      </div>
      {/* Read out what the tooltip shows while the chart has the keyboard. */}
      <div className="sr-only" aria-live="polite">
        {focused && shown !== null
          ? `${tipTime}: ${tipRows.map((r) => `${r.series.label} ${r.text}`).join(', ')}`
          : ''}
      </div>
      <ul className={styles.legend}>
        {legend.map((series) => (
          <li key={series.key} className={styles.legendItem}>
            <span className={cx(styles.dot, styles[`s${series.color}`])} />
            {series.label}
            {measured(series.values).length === 0 && (
              <span className={styles.legendNote}>Not measured yet</span>
            )}
          </li>
        ))}
        {line && (
          <li className={cx(styles.legendItem, styles.legendRight)}>
            <span className={cx(styles.dash, styles[`s${line.color}`])} />
            {line.label}
            {measured(line.values).length === 0 && (
              <span className={styles.legendNote}>Not measured yet</span>
            )}
            <span className={styles.scaleTag}>right scale</span>
          </li>
        )}
      </ul>
    </div>
  );
}
