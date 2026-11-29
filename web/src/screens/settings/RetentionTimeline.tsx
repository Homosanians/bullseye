import { useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { CELL_KEYS, type CellKey } from './retentionGrid';
import {
  tickLabel,
  timelineEnd,
  timelineText,
  timelineTicks,
  timelineX,
  visibleTicks,
  type CellNumbers,
  type KeptNumbers,
} from './retentionNumbers';
import styles from './RetentionTimeline.module.css';

/*
 * The retention timeline (retention grid plan, Task 7, look C; design-system/components.md, "RetentionTimeline"): how
 * long each kind of footage is kept, read only, over a log time axis (0, 12 h, 2 d, 7 d, 30 d, 150 d, further when
 * something keeps longer, in years). One lane per quality; in it regular footage and event footage in two hues of their
 * own (`--color-kept-regular`, `--color-kept-events`). A solid bar is what is kept now, a light extension what more
 * fits, a mark a cap that binds. The plot is one image whose text says every value; the measuring line (announced
 * politely) and the legend are outside it.
 */

const LANES: readonly { quality: 'high' | 'low'; cells: readonly [CellKey, CellKey] }[] = [
  { quality: 'high', cells: ['regularHigh', 'eventHigh'] },
  { quality: 'low', cells: ['regularLow', 'eventLow'] },
];

const pct = (value: number) => `${Number(value.toFixed(2))}%`;

function Bar({ cell, numbers, end }: { cell: CellKey; numbers: KeptNumbers; end: number }) {
  const kind = cell.startsWith('event') ? 'events' : 'regular';
  if (numbers.state === 'notKept') {
    return <div className={styles.bar} data-kind={kind} data-empty="" />;
  }
  const limit = numbers.cap ?? numbers.fits;
  const now =
    numbers.now === null ? null : limit === null ? numbers.now : Math.min(numbers.now, limit);
  const nowX = now === null ? 0 : timelineX(now, end);
  const limitX = limit === null ? null : timelineX(limit, end);
  const more = limitX !== null && limitX - nowX >= 0.005 ? limitX - nowX : null;
  const solid = now !== null && nowX > 0;
  return (
    <div
      className={styles.bar}
      data-kind={kind}
      data-bar-of={cell}
      data-limit={limit === null ? undefined : String(limit)}
    >
      {solid && (
        // The run's outer ends are round: the solid part's right end only when nothing more follows it.
        <span
          className={styles.now}
          data-bar={`${cell}-now`}
          data-end={more === null ? '' : undefined}
          style={{ width: pct(nowX) }}
        />
      )}
      {more !== null && (
        <span
          className={styles.more}
          data-bar={`${cell}-more`}
          data-start={solid ? undefined : ''}
          style={{ left: pct(nowX), width: pct(more) }}
        />
      )}
      {numbers.cap !== null && (
        <span
          className={styles.cap}
          data-bar={`${cell}-cap`}
          style={{ left: pct(timelineX(numbers.cap, end)) }}
        />
      )}
    </div>
  );
}

/** The track's own width, kept up to date; null until known (a test's DOM), when every tick is labelled. */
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

export function RetentionTimeline({ numbers }: { numbers: CellNumbers; today?: number }) {
  const { t } = useTranslation('core');
  const { ref, width } = useWidth();
  const end = timelineEnd(numbers);
  const ticks = timelineTicks(end);
  const labelled = visibleTicks(end, width);
  const estimating = CELL_KEYS.every(
    (key) =>
      numbers[key].state === 'notKept' || (numbers[key].fits === null && numbers[key].cap === null),
  );
  return (
    <div className={styles.root}>
      <div
        className={styles.plot}
        role="img"
        aria-label={timelineText(numbers)}
        data-retention-timeline=""
      >
        <div className={styles.labels}>
          {LANES.map((lane) => (
            <span key={lane.quality} className={styles.laneLabel}>
              {lane.quality === 'high'
                ? t('retentionTimeline.lane.high')
                : t('retentionTimeline.lane.low')}
            </span>
          ))}
        </div>
        <div ref={ref} className={styles.track}>
          {/* One gridline per tick, 0 included, across both lanes. */}
          {ticks.map((tick) => (
            <span
              key={tick}
              className={styles.gridline}
              data-gridline=""
              style={{ left: pct(timelineX(tick, end)) }}
            />
          ))}
          {LANES.map((lane) => (
            <div key={lane.quality} className={styles.lane}>
              {lane.cells.map((cell) => (
                <Bar key={cell} cell={cell} numbers={numbers[cell]} end={end} />
              ))}
            </div>
          ))}
        </div>
        <span />
        <div className={styles.ticks}>
          {labelled.map((tick, index) => (
            <span
              key={tick}
              className={styles.tick}
              data-tick=""
              data-edge={index === 0 ? 'start' : index === labelled.length - 1 ? 'end' : undefined}
              style={{ left: pct(timelineX(tick, end)) }}
            >
              {tickLabel(tick)}
            </span>
          ))}
        </div>
      </div>
      {/* Polite: a preview that leaves nothing estimated yet, or the first estimate, is said once, without a jump. */}
      <p className={styles.measuring} aria-live="polite">
        {estimating ? t('retentionTimeline.measuring') : ''}
      </p>
      <div className={styles.legend} data-legend="">
        <span className={styles.key}>
          <span className={styles.swatch} data-kind="regular" />
          {t('retentionTimeline.legend.regular')}
        </span>
        <span className={styles.key}>
          <span className={styles.swatch} data-kind="events" />
          {t('retentionTimeline.legend.events')}
        </span>
        <span className={styles.key}>
          <span className={styles.split} aria-hidden="true">
            <span data-shade="now" />
            <span data-shade="more" />
          </span>
          {t('retentionTimeline.legend.split')}
        </span>
        <span className={styles.key}>
          <span className={styles.capKey} />
          {t('retentionTimeline.legend.cap')}
        </span>
      </div>
    </div>
  );
}
