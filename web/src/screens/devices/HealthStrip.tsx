import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { CameraHealth, CameraHealthRange } from '../../api/types';
import { ChartTooltip } from '../../components/ChartTooltip';
import { tooltipLeft } from '../../components/chartScale';
import { cx } from '../../components/cx';
import { SegmentedControl } from '../../components/SegmentedControl';
import { KeyValueList, type KeyValueItem } from '../../components/SidePanel';
import { Skeleton } from '../../components/Skeleton';
import { Status } from '../../components/Status';
import { formatDateTime } from '../../time/boxTime';
import { spanWords } from '../system/healthProblemWords';
import { foldSpans, type HealthState, type ShownSpan } from './healthSpans';
import styles from './healthStrip.module.css';

const STATE_CLASS: Record<HealthState, string | undefined> = {
  recording: styles.recording,
  low_quality: styles.lowQuality,
  down: styles.down,
  flapping: styles.flapping,
  gap: styles.gap,
};

/** What was read, and for which camera and range: an answer for another range is never shown under this one. */
interface Answer {
  cameraId: string;
  range: CameraHealthRange;
  health: CameraHealth | null;
  failed: boolean;
}

/**
 * "Health" in the camera's panel Overview: the last 24 hours, 7 days or 30 days as one bar of
 * spans (recording, low quality only, down, keeps dropping, no footage; spans too narrow to show
 * fold together, `foldSpans`), each telling its words and times on hover, a tap or the keyboard's
 * focus, and under it the availability, the stream drops and the minutes of footage lost. A new
 * range shows its skeleton until its answer, and says so when it cannot be read.
 */
export function HealthStrip({ cameraId }: { cameraId: string }): JSX.Element {
  const api = useApi();
  const { t } = useTranslation('core');
  const [range, setRange] = useState<CameraHealthRange>('24h');
  const [answer, setAnswer] = useState<Answer | null>(null);
  const [tip, setTip] = useState<number | null>(null);
  const barRef = useRef<HTMLDivElement>(null);
  const tipRef = useRef<HTMLDivElement>(null);
  const tipId = useId();

  useEffect(() => {
    let live = true;
    api.getCameraHealth(cameraId, range).then(
      (health) => {
        if (live) setAnswer({ cameraId, range, health, failed: false });
      },
      () => {
        if (live) setAnswer({ cameraId, range, health: null, failed: true });
      },
    );
    return () => {
      live = false;
    };
  }, [api, cameraId, range]);

  const current = answer?.cameraId === cameraId && answer.range === range ? answer : null;
  const health = current?.health ?? null;
  const failed = current?.failed === true;
  const fromMs = health === null ? 0 : Date.parse(health.from);
  const toMs = health === null ? 0 : Date.parse(health.to);
  const lengthMs = Math.max(1, toMs - fromMs);
  const spans = useMemo(() => foldSpans(health?.spans ?? [], lengthMs), [health, lengthMs]);
  const tipped = tip === null ? undefined : spans[tip];

  // Beside its span, inside the bar's width, once its own width is known.
  useLayoutEffect(() => {
    const element = tipRef.current;
    const bar = barRef.current;
    if (!element || !bar || tipped === undefined) return;
    const middle = (tipped.fromMs + tipped.toMs) / 2;
    const width = bar.clientWidth;
    element.style.left = `${String(tooltipLeft(((middle - fromMs) / lengthMs) * width, element.offsetWidth, width))}px`;
  }, [tipped, fromMs, lengthMs]);

  const words = (state: HealthState | 'mixed'): string => {
    switch (state) {
      case 'mixed':
        return t('healthStrip.mixed');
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
  const when = (span: ShownSpan) =>
    t('healthProblems.span', {
      start: formatDateTime(span.fromMs),
      end: formatDateTime(span.toMs),
    });
  const partsWords = (span: ShownSpan) =>
    span.parts.map((part) => `${words(part.state)} ${spanWords(t, part.ms)}`).join(', ');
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
            ? t('healthStrip.judgedEvents')
            : t('healthStrip.judged'),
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
      {failed ? (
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
              {spans.map((span, i) => (
                <button
                  type="button"
                  key={span.fromMs}
                  data-testid="health-span"
                  data-state={span.state}
                  aria-label={`${span.state === 'mixed' ? partsWords(span) : words(span.state)}, ${when(span)}`}
                  aria-describedby={tip === i ? tipId : undefined}
                  className={cx(styles.span, STATE_CLASS[span.worst])}
                  style={{ width: `${String(((span.toMs - span.fromMs) / lengthMs) * 100)}%` }}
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
              ))}
            </div>
            {tipped !== undefined && (
              <ChartTooltip
                ref={tipRef}
                id={tipId}
                heading={when(tipped)}
                rows={tipped.parts.map((part) => ({
                  key: part.state,
                  name: words(part.state),
                  value: spanWords(t, part.ms),
                  mark: (
                    <span aria-hidden="true" className={cx(styles.mark, STATE_CLASS[part.state])} />
                  ),
                }))}
              />
            )}
          </div>
          <KeyValueList items={items} />
        </>
      )}
    </section>
  );
}
