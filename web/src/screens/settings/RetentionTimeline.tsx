import { useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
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
  rangeNote,
  type Range,
  type Run,
} from './retentionCalendar';
import { formatKeptLength, limitOf, type CellNumbers, type KeptNumbers } from './retentionNumbers';
import styles from './RetentionTimeline.module.css';

/*
 * The retention timeline back by dates (retention grid plan, Task 7: "your first option";
 * design-system/components.md, "RetentionTimeline"): read only, a calendar with today at its right end and the
 * farthest reach at its left, linear to 60 days and pressed smoothly past them, that part shaded. One lane per
 * quality, its label the quality over its reach in dates (above a full-width bar on a phone). A lane is one run of
 * colours: regular footage from today back, then the events kept apart beyond it; darker as far as footage is kept
 * now, paler as far as more fits, a gap between the two; a capped run at least a few pixels wide with its cap mark
 * beside it; a labelled dashed mark at a Fixed-days target the space does not reach. On the global page each lane
 * also gives its reach across cameras, the shortest camera's drawn as the guaranteed part (owner: "Range"). The
 * plot is one image whose text says every date; the measuring line (polite) and the legend, of only what is drawn,
 * are outside it.
 */

const LANES: readonly { quality: 'high' | 'low'; cells: readonly [CellKey, CellKey] }[] = [
  { quality: 'high', cells: ['regularHigh', 'eventHigh'] },
  { quality: 'low', cells: ['regularLow', 'eventLow'] },
];

/** The least width a run is drawn at, in pixels: a 12 h cap on a year's axis still shows. */
const MIN_RUN_PX = 6;

const pct = (value: number) => `${Number(value.toFixed(2))}%`;

/** A run where it is drawn: its right edge and width in percent, pushed left past a run widened before it. */
export interface Placed extends Run {
  right: number;
  width: number;
}

/** Red stub signature (round 3): the runs placed on an axis `width` pixels wide. */
export function placeRuns(runs: readonly Run[], span: number, width: number | null): Placed[] {
  const minPct = width === null ? 0 : (MIN_RUN_PX / width) * 100;
  let cursor = 100;
  return runs.map((run) => {
    const right = Math.min(calendarX(run.near, span), cursor);
    const left = Math.min(calendarX(run.far, span), right - minPct);
    cursor = left;
    return { ...run, right, width: right - left };
  });
}

function Lane({
  quality,
  regular,
  events,
  span,
  width,
  ticks,
  range,
}: {
  quality: 'high' | 'low';
  regular: KeptNumbers;
  events: KeptNumbers;
  span: number;
  width: number | null;
  ticks: readonly number[];
  range: Range | null;
}) {
  const placed = placeRuns(laneSegments(regular, events), span, width);
  const { caps, target } = laneMarks(regular, events);
  const regularLimit = regular.state === 'notKept' ? null : limitOf(regular);
  // A cap that ends a run is drawn beside that run; one that ends none stands on its own.
  const cappedRun = (at: number, kind: Run['kind']) =>
    placed.findIndex((run) => run.kind === kind && Math.abs(run.far - at) < 1e-9);
  const loose = caps.filter((cap) => cappedRun(cap.at, cap.kind) === -1);
  const capped = new Set(caps.map((cap) => cappedRun(cap.at, cap.kind)).filter((i) => i !== -1));
  return (
    <div
      className={styles.lane}
      data-lane={quality}
      data-regular-limit={regularLimit === null ? undefined : String(regularLimit)}
    >
      {/* On a phone the lane draws its own gridlines and shaded part: the label sits above it. */}
      {span > LINEAR_DAYS && (
        <span
          className={styles.laneCompressed}
          style={{ left: '0%', width: pct(calendarX(LINEAR_DAYS, span)) }}
        />
      )}
      {ticks.map((tick) => (
        <span
          key={tick}
          className={styles.laneGridline}
          style={{ left: pct(calendarX(tick, span)) }}
        />
      ))}
      {placed.map((run, index) => (
        <span
          key={`${run.kind}-${run.shade}-${String(index)}`}
          className={styles.run}
          data-run={`${run.kind}-${run.shade}`}
          // The run's two outer ends are round: today's end and the farthest.
          data-near={index === 0 ? '' : undefined}
          data-far={index === placed.length - 1 ? '' : undefined}
          // Where kept-now gives way to what fits, a gap marks the boundary.
          data-after-now={
            run.shade === 'fits' && placed[index - 1]?.shade === 'now' ? '' : undefined
          }
          data-capped={capped.has(index) ? '' : undefined}
          style={{ right: pct(100 - run.right), width: pct(run.width) }}
        />
      ))}
      {loose.map((cap) => (
        <span
          key={`cap-${cap.kind}`}
          className={styles.cap}
          data-cap={cap.kind}
          style={{ left: pct(calendarX(cap.at, span)) }}
        />
      ))}
      {target !== null && (
        <span
          className={styles.target}
          data-target=""
          style={{ left: pct(Math.max(1, calendarX(target, span))) }}
        >
          <span className={styles.targetLabel}>{formatKeptLength(target)}</span>
        </span>
      )}
      {range !== null && (
        // The shortest camera's reach: what every camera keeps at least, under the bar.
        <span
          className={styles.guaranteed}
          data-guaranteed=""
          style={{ right: pct(0), width: pct(100 - calendarX(range.min, span)) }}
        />
      )}
    </div>
  );
}

/** The axis's own width, kept up to date; null until known (a test's DOM), when every tick is drawn. */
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
}: {
  numbers: CellNumbers;
  /** The screen's one clock: the moment its numbers were worked out at. */
  today?: number;
  /** The global page: each lane's reach across cameras. */
  ranges?: { high: Range | null; low: Range | null };
}) {
  const { t } = useTranslation('core');
  const [drawn] = useState(() => Date.now());
  const at = today ?? drawn;
  const { ref, width } = useWidth();
  const span = calendarSpan(numbers);
  const ticks = calendarTicks(span, width, at);
  const estimating = CELL_KEYS.every(
    (key) =>
      numbers[key].state === 'notKept' ||
      numbers[key].state === 'sameAsRegular' ||
      (numbers[key].fits === null && numbers[key].cap === null),
  );
  // The legend says only what is drawn.
  const drawnRuns = LANES.flatMap((lane) =>
    laneSegments(numbers[lane.cells[0]], numbers[lane.cells[1]]),
  );
  const marks = LANES.map((lane) => laneMarks(numbers[lane.cells[0]], numbers[lane.cells[1]]));
  const has = {
    regular: drawnRuns.some((run) => run.kind === 'regular'),
    events: drawnRuns.some((run) => run.kind === 'events'),
    cap: marks.some((mark) => mark.caps.length > 0),
    target: marks.some((mark) => mark.target !== null),
    compressed: span > LINEAR_DAYS,
    range: ranges !== undefined && (ranges.high !== null || ranges.low !== null),
  };
  return (
    <div className={styles.root}>
      <div
        className={styles.plot}
        role="img"
        aria-label={calendarText(numbers, at, ranges)}
        data-retention-timeline=""
      >
        {/* The gridlines at the ticks, once across both lanes; the pressed older days shaded. */}
        <div className={styles.grid}>
          {has.compressed && (
            <span
              className={styles.compressed}
              data-compressed=""
              style={{ left: '0%', width: pct(calendarX(LINEAR_DAYS, span)) }}
            />
          )}
          {ticks.gridlines.map((tick) => (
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
                <span className={styles.note} data-lane-note="">
                  {range !== null ? rangeNote(range) : laneNote(regular, events, at)}
                </span>
              </span>
              <Lane
                quality={lane.quality}
                regular={regular}
                events={events}
                span={span}
                width={width}
                ticks={ticks.gridlines}
                range={range}
              />
            </div>
          );
        })}
        {/* Measured here: the dates' row is drawn at every width (the shared gridlines are not, on a phone). */}
        <div ref={ref} className={styles.ticks}>
          {[ticks.today, ...ticks.steps, ticks.far]
            .filter((tick) => tick !== null)
            .map((tick) => (
              <span
                key={tick.daysAgo}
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
      {/* Polite: the first estimate, or a preview that leaves nothing estimated, is said once. */}
      <p className={styles.measuring} aria-live="polite">
        {estimating ? t('retentionTimeline.measuring') : ''}
      </p>
      <div className={styles.legend} data-legend="">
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
        <span className={styles.key} data-key="shades">
          {t('retentionTimeline.legend.shades')}
        </span>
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
      </div>
    </div>
  );
}
