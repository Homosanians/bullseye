import { useEffect, useId, useLayoutEffect, useRef, useState, type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { CameraHealth, CameraHealthRange, HealthSpan } from '../../api/types';
import { ChartTooltip } from '../../components/ChartTooltip';
import { tooltipLeft } from '../../components/chartScale';
import { cx } from '../../components/cx';
import { SegmentedControl } from '../../components/SegmentedControl';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { Skeleton } from '../../components/Skeleton';
import { Status } from '../../components/Status';
import { formatDateTime } from '../../time/boxTime';
import { spanWords } from '../system/healthProblemWords';
import styles from './healthStrip.module.css';

/** The states the strip draws; one this build does not know is drawn, and said, as recording. */
const STATES = ['recording', 'low_quality', 'down', 'flapping', 'gap'] as const;
type State = (typeof STATES)[number];

const stateOf = (span: HealthSpan): State =>
  (STATES as readonly string[]).includes(span.state) ? (span.state as State) : 'recording';

const STATE_CLASS: Record<State, string | undefined> = {
  recording: styles.recording,
  low_quality: styles.lowQuality,
  down: styles.down,
  flapping: styles.flapping,
  gap: styles.gap,
};

/**
 * "Health" in the camera's panel Overview: the last 24 hours, 7 days or 30 days as one bar of
 * spans (recording, low quality only, down, keeps dropping, no footage), each telling its words
 * and times on hover, a tap or the keyboard's focus, and under it the availability (expected
 * downtime left out), the stream drops and the minutes of footage lost.
 */
export function HealthStrip({ cameraId }: { cameraId: string }): JSX.Element {
  const api = useApi();
  const { t } = useTranslation('core');
  const [range, setRange] = useState<CameraHealthRange>('24h');
  const [health, setHealth] = useState<CameraHealth | null>(null);
  const [failed, setFailed] = useState(false);
  const [tip, setTip] = useState<number | null>(null);
  const barRef = useRef<HTMLDivElement>(null);
  const tipRef = useRef<HTMLDivElement>(null);
  const tipId = useId();

  useEffect(() => {
    let live = true;
    api.getCameraHealth(cameraId, range).then(
      (answer) => {
        if (!live) return;
        setHealth(answer);
        setFailed(false);
      },
      () => {
        if (live) setFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, cameraId, range]);

  const fromMs = health === null ? 0 : Date.parse(health.from);
  const toMs = health === null ? 0 : Date.parse(health.to);
  const lengthMs = Math.max(1, toMs - fromMs);
  const spans = health?.spans ?? [];
  const tipped = tip === null ? undefined : spans[tip];

  // Beside its span, inside the bar's width, once its own width is known.
  useLayoutEffect(() => {
    const element = tipRef.current;
    const bar = barRef.current;
    if (!element || !bar || tipped === undefined) return;
    const middle = (Date.parse(tipped.from) + Date.parse(tipped.to)) / 2;
    const width = bar.clientWidth;
    element.style.left = `${String(tooltipLeft(((middle - fromMs) / lengthMs) * width, element.offsetWidth, width))}px`;
  }, [tipped, fromMs, lengthMs]);

  const words = (state: State): string => {
    switch (state) {
      case 'low_quality':
        return t('healthStrip.lowQuality');
      case 'down':
        return t('healthStrip.down');
      case 'flapping':
        return t('healthStrip.flapping');
      case 'gap':
        return t('healthStrip.gap');
      default:
        return health?.mode === 'events' ? t('healthStrip.working') : t('healthStrip.recording');
    }
  };
  const when = (span: HealthSpan) =>
    t('healthProblems.span', { start: formatDateTime(span.from), end: formatDateTime(span.to) });
  const rangeWords: Record<CameraHealthRange, string> = {
    '24h': t('healthStrip.day'),
    '7d': t('healthStrip.week'),
    '30d': t('healthStrip.month'),
  };

  const bone = <Skeleton width="5em" />;
  const items: KeyValueItem[] = [
    {
      key: 'availability',
      label: t('healthStrip.availability'),
      value:
        health === null
          ? bone
          : health.availabilityPercent === null
            ? t('healthStrip.notRecorded')
            : t('healthStrip.percent', { percent: String(health.availabilityPercent) }),
      detail:
        health === null || health.availabilityPercent === null
          ? undefined
          : health.mode === 'events'
            ? t('healthStrip.leftOutEvents')
            : t('healthStrip.leftOut'),
    },
    {
      key: 'drops',
      label: t('healthStrip.drops'),
      value: health === null ? bone : String(health.drops),
    },
    {
      key: 'lost',
      label: t('healthStrip.minutesLost'),
      value: health === null ? bone : t('healthStrip.minutes', { count: health.minutesLost }),
    },
  ];

  return (
    <section
      aria-label={t('healthStrip.title')}
      aria-busy={(health === null && !failed) || undefined}
      className={styles.healthStrip}
    >
      <div className={styles.head}>
        <span className={styles.title}>{t('healthStrip.title')}</span>
        <SegmentedControl
          label={t('healthStrip.range')}
          options={[
            { value: '24h', label: rangeWords['24h'] },
            { value: '7d', label: rangeWords['7d'] },
            { value: '30d', label: rangeWords['30d'] },
          ]}
          value={range}
          onChange={(next) => {
            setTip(null);
            setRange(next);
          }}
        />
      </div>
      {failed && health === null ? (
        <Status>{t('healthStrip.loadFailed')}</Status>
      ) : (
        <>
          <div className={styles.chart}>
            <div
              ref={barRef}
              role="group"
              aria-label={t('healthStrip.bar', { range: rangeWords[range] })}
              className={styles.bar}
              onPointerLeave={() => {
                setTip(null);
              }}
            >
              {spans.map((span, i) => {
                const state = stateOf(span);
                const share = ((Date.parse(span.to) - Date.parse(span.from)) / lengthMs) * 100;
                return (
                  <button
                    type="button"
                    key={span.from}
                    data-testid="health-span"
                    data-state={state}
                    aria-label={`${words(state)}, ${when(span)}`}
                    aria-describedby={tip === i ? tipId : undefined}
                    className={cx(styles.span, STATE_CLASS[state])}
                    style={{ width: `${String(share)}%` }}
                    onPointerEnter={() => {
                      setTip(i);
                    }}
                    onClick={() => {
                      setTip(i);
                    }}
                    onFocus={() => {
                      setTip(i);
                    }}
                    onBlur={() => {
                      setTip(null);
                    }}
                  />
                );
              })}
            </div>
            {tipped !== undefined && (
              <ChartTooltip
                ref={tipRef}
                id={tipId}
                heading={when(tipped)}
                rows={[
                  {
                    key: 'state',
                    name: words(stateOf(tipped)),
                    value: spanWords(t, Date.parse(tipped.to) - Date.parse(tipped.from)),
                    mark: (
                      <span
                        aria-hidden="true"
                        className={cx(styles.mark, STATE_CLASS[stateOf(tipped)])}
                      />
                    ),
                  },
                ]}
              />
            )}
          </div>
          <KeyValueList items={items} />
        </>
      )}
    </section>
  );
}
