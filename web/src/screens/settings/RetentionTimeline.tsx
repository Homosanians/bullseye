import { useEffect, useLayoutEffect, useRef, useState, type PointerEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ChartTooltip } from '../../components/ChartTooltip';
import { tooltipLeft } from '../../components/chartScale';
import { CELL_KEYS, type CellKey } from './retentionGrid';
import {
  LINEAR_DAYS,
  calendarSpan,
  calendarText,
  calendarTicks,
  calendarX,
  laneMarks,
  laneNote,
  laneSegments,
  laneTipId,
  laneTips,
  rangePart,
  type Range,
  type Run,
  type Tick,
} from './retentionCalendar';
import { limitOf, type CellNumbers, type KeptNumbers } from './retentionNumbers';
import styles from './RetentionTimeline.module.css';

/*
 * The retention timeline back by dates (design-system/components.md,
 * "RetentionTimeline"): read only, a calendar with today at its right end and the
 * farthest reach at its left, linear to 60 days and pressed smoothly past them, that part hatched. One lane per
 * quality, named as the rows, its line the rows' numbers by kind (above a full-width bar on a phone). A lane is one run
 * of colours: regular footage from today back, then the events kept apart beyond it; solid as far as footage is kept
 * now, faint as far as more fits; a capped regular run at least 14 px wide, its cap at its end and nothing over it;
 * under Fixed days a dashed track from the bar's end to a dashed target, "30 days set". On the global page each lane
 * also gives its range across cameras where they differ, a line under the bar for the shortest (owner).
 * The plot is one image whose text says every date; the measuring line (polite) and the legend, of only what is
 * drawn, are outside it. Each drawn thing but the hatching carries a tip, the shared
 * chart tooltip in its one-line form, at the pointer: shown on hover, or on a tap until a tap
 * elsewhere. Nothing in the image takes the
 * keyboard: its text alternative already says every tip's figure.
 */

/** The room between a lane and its tip, in pixels: `--space-1`. */
const TIP_GAP_PX = 4;

/** A box's edges in pixels, in the chart's box. */
interface Edges {
  left: number;
  right: number;
  top: number;
  bottom: number;
}

/**
 * Where a tip goes: beside the pointer's x (clamped to its lane), inside the chart's box (`tooltipLeft`); under the
 * lane, or above it where under would reach the dates (the low lane), unless above would leave the box.
 */
export function tipPlace({
  x,
  lane,
  ticksTop,
  tip,
  boxWidth,
}: {
  x: number;
  lane: Edges;
  ticksTop: number;
  tip: { width: number; height: number };
  boxWidth: number;
}): { left: number; top: number } {
  const at = Math.min(Math.max(x, lane.left), lane.right);
  const left = tooltipLeft(at, tip.width, boxWidth);
  const under = lane.bottom + TIP_GAP_PX;
  const over = lane.top - TIP_GAP_PX - tip.height;
  return { left, top: under + tip.height > ticksTop && over >= 0 ? over : under };
}

const LANES: readonly { quality: 'high' | 'low'; cells: readonly [CellKey, CellKey] }[] = [
  { quality: 'high', cells: ['regularHigh', 'eventHigh'] },
  { quality: 'low', cells: ['regularLow', 'eventLow'] },
];

/** The least width of a lane's regular footage, in pixels: a 12 h cap on a year's axis can still be read. */
const MIN_REGULAR_PX = 14;
/** A run narrower than this draws nothing: no sliver for footage that does not exist. */
const MIN_RUN_PX = 1;

const pct = (value: number) => `${Number(value.toFixed(2))}%`;

/** A run where it is drawn: its right edge and width in percent. */
export interface Placed extends Run {
  right: number;
  width: number;
}

/**
 * The runs placed on an axis `width` pixels wide (null: as they fall). The regular footage, near today, is at least
 * `MIN_REGULAR_PX` wide; the runs beyond it start where it ends, never over it, and a run left with no width of its own
 * is not drawn.
 */
export function placeRuns(runs: readonly Run[], span: number, width: number | null): Placed[] {
  const px = (pct: number) => (width === null ? Number.POSITIVE_INFINITY : (pct / 100) * width);
  const regular = runs.filter((run) => run.kind === 'regular');
  const regularFar = regular.at(-1)?.far ?? 0;
  const naturalLeft = calendarX(regularFar, span);
  const floor =
    width === null || regular.length === 0
      ? naturalLeft
      : Math.min(naturalLeft, 100 - (MIN_REGULAR_PX / width) * 100);
  let cursor = 100;
  const placed: Placed[] = [];
  for (const run of runs) {
    const right = Math.min(calendarX(run.near, span), cursor);
    const natural = calendarX(run.far, span);
    // The regular block's farthest run reaches the floor; every run stops where the one before it began.
    const left =
      run.kind === 'regular' && run.far === regularFar ? Math.min(natural, floor) : natural;
    const drawn = Math.min(left, right);
    cursor = drawn;
    if (px(right - drawn) >= MIN_RUN_PX) placed.push({ ...run, right, width: right - drawn });
  }
  return placed;
}

function Lane({
  quality,
  regular,
  events,
  span,
  width,
  gridlines,
  range,
}: {
  quality: 'high' | 'low';
  regular: KeptNumbers;
  events: KeptNumbers;
  span: number;
  width: number | null;
  gridlines: readonly number[];
  range: Range | null;
}) {
  const { t } = useTranslation('core');
  const placed = placeRuns(laneSegments(regular, events), span, width);
  const { caps, target } = laneMarks(regular, events);
  const regularLimit = regular.state === undefined ? limitOf(regular) : null;
  // A cap that ends a run sits at that run's drawn end; one that ends none stands on its own.
  const endsRun = (at: number, kind: Run['kind']) =>
    placed.findIndex((run) => run.kind === kind && Math.abs(run.far - at) < 1e-9);
  const capped = new Set(caps.map((cap) => endsRun(cap.at, cap.kind)).filter((i) => i !== -1));
  // Where each cap is drawn: at the drawn end of the run it ends, else at its own date.
  const capLeft = (cap: (typeof caps)[number]) => {
    const run = placed[endsRun(cap.at, cap.kind)];
    return run === undefined ? calendarX(cap.at, span) : run.right - run.width;
  };
  return (
    <div
      className={styles.lane}
      data-lane={quality}
      data-regular-limit={regularLimit === null ? undefined : String(regularLimit)}
    >
      {/*
        On a phone the lane draws its own gridlines and hatching: its label sits above it. They
        reach a gap past the lane on purpose, so the lanes' lines join (data-overlay: the sweep
        knows it).
      */}
      {span > LINEAR_DAYS && (
        <span
          className={styles.laneCompressed}
          data-overlay=""
          style={{ left: '0%', width: pct(calendarX(LINEAR_DAYS, span)) }}
        />
      )}
      {gridlines.map((tick) => (
        <span
          key={tick}
          className={styles.laneGridline}
          data-overlay=""
          style={{ left: pct(calendarX(tick, span)) }}
        />
      ))}
      {target !== null && regularLimit !== null && (
        // Fixed days: what the space does not reach of the row's days, dashed, from the bar's end to the target.
        <span
          className={styles.shortfall}
          data-shortfall=""
          style={{
            left: pct(calendarX(target, span)),
            width: pct(calendarX(regularLimit, span) - calendarX(target, span)),
          }}
        />
      )}
      {placed.map((run, index) => (
        <span
          key={`${run.kind}-${run.shade}-${String(index)}`}
          className={styles.run}
          data-run={`${run.kind}-${run.shade}`}
          // The run's two outer ends are round: today's end and the farthest.
          data-near={index === 0 ? '' : undefined}
          data-far={index === placed.length - 1 ? '' : undefined}
          // Where kept now gives way to what fits, a gap marks the boundary.
          data-after-now={
            run.shade === 'fits' && placed[index - 1]?.shade === 'now' ? '' : undefined
          }
          data-capped={capped.has(index) ? '' : undefined}
          data-tip={laneTipId(quality, run)}
          style={{ right: pct(100 - run.right), width: pct(run.width) }}
        />
      ))}
      {caps.map((cap) => (
        <span
          key={`cap-${cap.kind}`}
          className={styles.cap}
          data-cap={cap.kind}
          data-tip={laneTipId(quality, { cap: cap.kind })}
          style={{ left: pct(capLeft(cap)) }}
        />
      ))}
      {target !== null && (
        <span
          className={styles.target}
          data-target=""
          style={{ left: pct(Math.max(1, calendarX(target, span))) }}
        >
          <span className={styles.targetLabel}>
            {t('retentionTimeline.targetSet', { count: Math.round(target) })}
          </span>
        </span>
      )}
      {range !== null && rangePart(range) !== null && (
        // The shortest camera's reach, what every camera keeps at least: a line under the bar.
        <span
          className={styles.guaranteed}
          data-guaranteed=""
          data-tip={laneTipId(quality, 'range')}
          // At least 12 px long (the CSS minimum), with a tick at its end.
          data-min-px="12"
          style={{ right: pct(0), width: pct(100 - calendarX(range.min, span)) }}
        />
      )}
    </div>
  );
}

/** An element's own width, kept up to date; null until known (a test's DOM). */
function useWidth() {
  const ref = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState<number | null>(null);
  useLayoutEffect(() => {
    const element = ref.current;
    if (!element) return;
    const read = () => {
      setWidth(element.clientWidth > 0 ? element.clientWidth : null);
    };
    read();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(read);
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, []);
  return { ref, width };
}

function Swatches({ kind }: { kind: 'regular' | 'events' }) {
  return (
    <span className={styles.pair} data-kind={kind}>
      <span data-shade="now" />
      <span data-shade="fits" />
    </span>
  );
}

export function RetentionTimeline({
  numbers,
  today,
  ranges,
  provisional = false,
}: {
  numbers: CellNumbers;
  /** The screen's one clock: the moment its numbers were worked out at. */
  today?: number;
  /** The global page: each lane's reach across cameras. */
  ranges?: { high: Range | null; low: Range | null };
  /** Some of the numbers are an early estimate from a live bitrate, before an hour of recording is measured. */
  provisional?: boolean;
}) {
  const { t } = useTranslation('core');
  const [drawn] = useState(() => Date.now());
  const at = today ?? drawn;
  const { ref, width } = useWidth();
  const span = calendarSpan(numbers, ranges);
  const axis = calendarTicks(span, width, at);
  const estimating = CELL_KEYS.every(
    (key) =>
      numbers[key].state !== undefined || (numbers[key].fits === null && numbers[key].cap === null),
  );
  // The legend says only what is drawn.
  const drawnRuns = LANES.flatMap((lane) =>
    laneSegments(numbers[lane.cells[0]], numbers[lane.cells[1]]),
  );
  const marks = LANES.map((lane) => laneMarks(numbers[lane.cells[0]], numbers[lane.cells[1]]));
  const has = {
    regular: drawnRuns.some((run) => run.kind === 'regular'),
    events: drawnRuns.some((run) => run.kind === 'events'),
    shades:
      drawnRuns.some((run) => run.shade === 'now') && drawnRuns.some((run) => run.shade === 'fits'),
    cap: marks.some((mark) => mark.caps.length > 0),
    target: marks.some((mark) => mark.target !== null),
    compressed: span > LINEAR_DAYS,
    range:
      ranges !== undefined && (rangePart(ranges.high) !== null || rangePart(ranges.low) !== null),
  };
  // A quiet step keeps its gridline and draws no label.
  const labels = [axis.today, ...axis.steps.filter((tick) => tick.quiet !== true), axis.far].filter(
    (tick): tick is Tick => tick !== null,
  );
  // The tips of every drawn thing, worked out from the numbers shown, so a tip is never stale.
  const tips = Object.fromEntries(
    LANES.flatMap((lane) =>
      Object.entries(
        laneTips(
          lane.quality,
          lane.cells,
          numbers[lane.cells[0]],
          numbers[lane.cells[1]],
          ranges?.[lane.quality] ?? null,
          at,
        ),
      ),
    ),
  );
  // What the pointer (or the last tap) is on, and its x in the chart's box.
  const [pointed, setPointed] = useState<{ id: string; x: number } | null>(null);
  const tip = pointed === null ? undefined : tips[pointed.id];
  const chartRef = useRef<HTMLDivElement>(null);
  const tipRef = useRef<HTMLDivElement>(null);
  // The drawn thing under the pointer that has a tip, and where the pointer is; null over anything else.
  const pointAt = (event: PointerEvent) => {
    const target = event.target instanceof Element ? event.target.closest('[data-tip]') : null;
    const id = target?.getAttribute('data-tip') ?? null;
    const box = chartRef.current?.getBoundingClientRect();
    setPointed(id === null ? null : { id, x: event.clientX - (box?.left ?? 0) });
  };

  // At the pointer's x, under its lane (above it where under would cover the dates), once its size is known.
  useLayoutEffect(() => {
    const element = tipRef.current;
    const chart = chartRef.current;
    if (!element || !chart || pointed === null) return;
    const anchor = chart.querySelector(`[data-tip="${pointed.id}"]`);
    if (!anchor) return;
    const box = chart.getBoundingClientRect();
    const drawnAt = anchor.getBoundingClientRect();
    const lane = anchor.closest('[data-lane]')?.getBoundingClientRect() ?? drawnAt;
    const place = tipPlace({
      x: pointed.x,
      lane: {
        left: lane.left - box.left,
        right: lane.right - box.left,
        top: Math.min(lane.top, drawnAt.top) - box.top,
        bottom: Math.max(lane.bottom, drawnAt.bottom) - box.top,
      },
      ticksTop: (ref.current?.getBoundingClientRect().top ?? box.bottom) - box.top,
      tip: { width: element.offsetWidth, height: element.offsetHeight },
      boxWidth: box.width,
    });
    element.style.left = `${String(place.left)}px`;
    element.style.top = `${String(place.top)}px`;
  }, [pointed, tip, width, ref]);

  // A tap anywhere but on the chart hides the tip (a finger has no "leave").
  const open = tip !== undefined;
  useEffect(() => {
    if (!open) return;
    function onDown(event: globalThis.PointerEvent) {
      const chart = chartRef.current;
      if (chart && event.target instanceof Node && chart.contains(event.target)) return;
      setPointed(null);
    }
    document.addEventListener('pointerdown', onDown);
    return () => {
      document.removeEventListener('pointerdown', onDown);
    };
  }, [open]);

  return (
    <div className={styles.root}>
      <div
        ref={chartRef}
        className={styles.chart}
        onPointerMove={(event) => {
          if (event.pointerType !== 'touch') pointAt(event);
        }}
        onPointerDown={(event) => {
          // A tap shows the tip of what it lands on, at the tap's x, and hides it on anything else.
          pointAt(event);
        }}
        onPointerLeave={(event) => {
          if (event.pointerType !== 'touch') setPointed(null);
        }}
      >
        <div
          className={styles.plot}
          role="img"
          aria-label={calendarText(numbers, at, ranges)}
          data-retention-timeline=""
        >
          {/* The gridlines once across both lanes (the far end's always); the pressed older days hatched. */}
          <div className={styles.grid}>
            {has.compressed && (
              <span
                className={styles.compressed}
                data-compressed=""
                style={{ left: '0%', width: pct(calendarX(LINEAR_DAYS, span)) }}
              />
            )}
            {axis.gridlines.map((tick) => (
              <span
                key={tick}
                className={styles.gridline}
                style={{ left: pct(calendarX(tick, span)) }}
              />
            ))}
          </div>
          {LANES.map((lane, index) => {
            const [regularKey, eventKey] = lane.cells;
            const regular = numbers[regularKey];
            const events = numbers[eventKey];
            const range = ranges?.[lane.quality] ?? null;
            const note = laneNote(regular, events, at);
            const part = rangePart(range);
            return (
              <div
                key={lane.quality}
                className={styles.laneRow}
                data-lane-row={lane.quality}
                style={{ gridRow: String(index + 1) }}
              >
                <span className={styles.laneLabel}>
                  <span className={styles.quality}>
                    {lane.quality === 'high'
                      ? t('retentionTimeline.lane.high')
                      : t('retentionTimeline.lane.low')}
                  </span>
                  {/* One short line: a date, "last 12 h", or on the global page the cameras' range, never broken. */}
                  <span className={styles.note} data-lane-note="">
                    {part ?? note}
                  </span>
                </span>
                <Lane
                  quality={lane.quality}
                  regular={regular}
                  events={events}
                  span={span}
                  width={width}
                  gridlines={axis.gridlines}
                  range={range}
                />
              </div>
            );
          })}
          {/* Measured here: the dates' row is drawn at every width (the shared gridlines are not, on a phone). */}
          <div ref={ref} className={styles.ticks}>
            {labels.map((tick) => (
              <span
                key={`${tick.anchor}-${String(tick.daysAgo)}`}
                className={styles.tick}
                data-tick=""
                data-edge={tick.anchor}
                style={{ left: pct(calendarX(tick.daysAgo, span)) }}
              >
                {tick.label}
              </span>
            ))}
          </div>
        </div>
        {tip !== undefined && <ChartTooltip ref={tipRef} heading={tip.heading} line={tip.line} />}
      </div>
      {/* Polite: the first estimate, or a preview that leaves nothing estimated, is said once; an early estimate as well. */}
      <p className={styles.measuring} aria-live="polite">
        {estimating
          ? t('retentionTimeline.measuring')
          : provisional
            ? t('retentionTimeline.early')
            : ''}
      </p>
      <div className={styles.legend} data-legend="">
        <span className={styles.group}>
          {has.regular && (
            <span className={styles.key} data-key="regular">
              <Swatches kind="regular" />
              {t('retentionTimeline.legend.regular')}
            </span>
          )}
          {has.events && (
            <span className={styles.key} data-key="events">
              <Swatches kind="events" />
              {t('retentionTimeline.legend.events')}
            </span>
          )}
          {has.shades && (
            <span className={styles.key} data-key="shades">
              <span className={styles.pair} data-kind={has.regular ? 'regular' : 'events'}>
                <span data-shade="fits" />
              </span>
              {t('retentionTimeline.legend.shades')}
            </span>
          )}
        </span>
        {/* The marks stay together: on a phone they wrap as one row, so none stands alone. */}
        <span className={styles.group}>
          {has.cap && (
            <span className={styles.key} data-key="cap">
              <span className={styles.capKey} />
              {t('retentionTimeline.legend.cap')}
            </span>
          )}
          {has.target && (
            <span className={styles.key} data-key="target">
              <span className={styles.targetKey} />
              {t('retentionTimeline.legend.target')}
            </span>
          )}
          {has.compressed && (
            <span className={styles.key} data-key="compressed">
              <span className={styles.compressedKey} />
              {t('retentionTimeline.legend.compressed')}
            </span>
          )}
          {has.range && (
            <span className={styles.key} data-key="range">
              <span className={styles.rangeKey} />
              {t('retentionTimeline.legend.range')}
            </span>
          )}
        </span>
      </div>
    </div>
  );
}
