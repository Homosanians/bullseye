import { useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { CELL_KEYS, type CellKey } from './retentionGrid';
import {
  calendarSpan,
  calendarText,
  calendarTicks,
  calendarX,
  laneMarks,
  laneNote,
  laneSegments,
} from './retentionCalendar';
import type { CellNumbers, KeptNumbers } from './retentionNumbers';
import styles from './RetentionTimeline.module.css';

/*
 * The retention timeline back by dates (retention grid plan, Task 7: "your first option";
 * design-system/components.md, "RetentionTimeline"): read only, a calendar with today at its right end and the
 * farthest reach at its left, linear to 60 days and pressed smoothly past them (`retentionCalendar.ts`). One lane per
 * quality, its label the quality over its reach in dates ("from 17 Nov, fits back to 16 Nov"). A lane is one run of
 * colours: regular footage from today back, then the events kept apart beyond it; solid as far as footage is kept
 * now, light as far as more fits; a mark where a cap binds; a dashed mark at a Fixed-days target the space does not
 * reach. The plot is one image whose text says every cell's dates; the measuring line (polite) and the legend are
 * outside it.
 */

const LANES: readonly { quality: 'high' | 'low'; cells: readonly [CellKey, CellKey] }[] = [
  { quality: 'high', cells: ['regularHigh', 'eventHigh'] },
  { quality: 'low', cells: ['regularLow', 'eventLow'] },
];

const pct = (value: number) => `${Number(value.toFixed(2))}%`;
const limitOf = (numbers: KeptNumbers) => numbers.cap ?? numbers.fits;

function Lane({
  quality,
  regular,
  events,
  span,
}: {
  quality: 'high' | 'low';
  regular: KeptNumbers;
  events: KeptNumbers;
  span: number;
}) {
  const runs = laneSegments(regular, events);
  const { caps, target } = laneMarks(regular, events);
  const regularLimit = regular.state === 'notKept' ? null : limitOf(regular);
  return (
    <div
      className={styles.lane}
      data-lane={quality}
      data-regular-limit={regularLimit === null ? undefined : String(regularLimit)}
    >
      {runs.map((run, index) => {
        const left = calendarX(run.far, span);
        const right = calendarX(run.near, span);
        return (
          <span
            key={`${run.kind}-${run.shade}-${String(index)}`}
            className={styles.run}
            data-run={`${run.kind}-${run.shade}`}
            // The run's two outer ends are round: today's end and the farthest.
            data-near={index === 0 ? '' : undefined}
            data-far={index === runs.length - 1 ? '' : undefined}
            style={{ left: pct(left), width: pct(right - left) }}
          />
        );
      })}
      {caps.map((cap) => (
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
          style={{ left: pct(calendarX(target, span)) }}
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

export function RetentionTimeline({
  numbers,
  today,
}: {
  numbers: CellNumbers;
  today?: number;
  ranges?: { high: { min: number; max: number } | null; low: { min: number; max: number } | null };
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
  return (
    <div className={styles.root}>
      <div
        className={styles.plot}
        role="img"
        aria-label={calendarText(numbers, at)}
        data-retention-timeline=""
      >
        {/* The gridlines at the ticks, once across both lanes; today's line at the right end. */}
        <div ref={ref} className={styles.grid}>
          {ticks.map((tick) => (
            <span
              key={tick.daysAgo}
              className={styles.gridline}
              style={{ left: pct(calendarX(tick.daysAgo, span)) }}
            />
          ))}
        </div>
        {LANES.map((lane, index) => {
          const [regularKey, eventKey] = lane.cells;
          const regular = numbers[regularKey];
          const events = numbers[eventKey];
          return (
            <div
              key={lane.quality}
              className={styles.laneRow}
              style={{ gridRow: String(index + 1) }}
            >
              <span className={styles.laneLabel}>
                <span className={styles.quality}>
                  {lane.quality === 'high'
                    ? t('retentionTimeline.lane.high')
                    : t('retentionTimeline.lane.low')}
                </span>
                <span className={styles.note} data-lane-note="">
                  {laneNote(regular, events, at)}
                </span>
              </span>
              <Lane quality={lane.quality} regular={regular} events={events} span={span} />
            </div>
          );
        })}
        <div className={styles.ticks}>
          {ticks.map((tick) => (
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
        <span className={styles.key} data-key="">
          <span className={styles.swatch} data-swatch="regular" />
          {t('retentionTimeline.legend.regular')}
        </span>
        <span className={styles.key} data-key="">
          <span className={styles.swatch} data-swatch="events" />
          {t('retentionTimeline.legend.events')}
        </span>
        <span className={styles.key} data-key="">
          <span className={styles.swatch} data-swatch="now" />
          {t('retentionTimeline.legend.now')}
        </span>
        <span className={styles.key} data-key="">
          <span className={styles.swatch} data-swatch="fits" />
          {t('retentionTimeline.legend.fits')}
        </span>
        <span className={styles.key} data-key="">
          <span className={styles.capKey} />
          {t('retentionTimeline.legend.cap')}
        </span>
      </div>
    </div>
  );
}
