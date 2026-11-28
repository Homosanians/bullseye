import { useTranslation } from 'react-i18next';
import { CELL_KEYS, type CellKey } from './retentionGrid';
import {
  tickLabel,
  timelineEnd,
  timelineText,
  timelineTicks,
  timelineX,
  type CellNumbers,
  type KeptNumbers,
} from './retentionNumbers';
import styles from './RetentionTimeline.module.css';

/*
 * The retention timeline (retention grid plan, Task 7, look C; design-system/components.md, "RetentionTimeline"): how
 * long each kind of footage is kept, read only, over a log time axis (0, 12 h, 2 d, 7 d, 30 d, 150 d, further when
 * something keeps longer). One lane per quality; in it regular footage and event footage in two hues. A solid bar is
 * what is kept now, a light extension what more fits, a mark a cap that binds. One image whose text says every value.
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
  return (
    <div
      className={styles.bar}
      data-kind={kind}
      data-bar-of={cell}
      data-limit={limit === null ? undefined : String(limit)}
    >
      {now !== null && nowX > 0 && (
        <span className={styles.now} data-bar={`${cell}-now`} style={{ width: pct(nowX) }} />
      )}
      {more !== null && (
        <span
          className={styles.more}
          data-bar={`${cell}-more`}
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

export function RetentionTimeline({ numbers }: { numbers: CellNumbers }) {
  const { t } = useTranslation('core');
  const end = timelineEnd(numbers);
  const ticks = timelineTicks(end);
  const estimating = CELL_KEYS.every(
    (key) =>
      numbers[key].state === 'notKept' || (numbers[key].fits === null && numbers[key].cap === null),
  );
  return (
    <div
      className={styles.root}
      role="img"
      aria-label={timelineText(numbers)}
      data-retention-timeline=""
    >
      <div className={styles.plot}>
        {LANES.map((lane) => (
          <div key={lane.quality} className={styles.lane}>
            <span className={styles.laneLabel}>
              {lane.quality === 'high'
                ? t('retentionTimeline.lane.high')
                : t('retentionTimeline.lane.low')}
            </span>
            <div className={styles.track}>
              {ticks.map((tick) => (
                <span
                  key={tick}
                  className={styles.gridline}
                  style={{ left: pct(timelineX(tick, end)) }}
                />
              ))}
              {lane.cells.map((cell) => (
                <Bar key={cell} cell={cell} numbers={numbers[cell]} end={end} />
              ))}
            </div>
          </div>
        ))}
        <div className={styles.axis}>
          <span />
          <div className={styles.ticks}>
            {ticks.map((tick, index) => (
              <span
                key={tick}
                className={styles.tick}
                data-tick=""
                data-edge={index === 0 ? 'start' : index === ticks.length - 1 ? 'end' : undefined}
                style={{ left: pct(timelineX(tick, end)) }}
              >
                {tickLabel(tick)}
              </span>
            ))}
          </div>
        </div>
      </div>
      {estimating && <p className={styles.measuring}>{t('retentionTimeline.measuring')}</p>}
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
          <span className={styles.swatch} data-shade="now" />
          {t('retentionTimeline.legend.now')}
        </span>
        <span className={styles.key}>
          <span className={styles.swatch} data-shade="more" />
          {t('retentionTimeline.legend.more')}
        </span>
        <span className={styles.key}>
          <span className={styles.capKey} />
          {t('retentionTimeline.legend.cap')}
        </span>
      </div>
    </div>
  );
}
