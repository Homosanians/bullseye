import type { TFunction } from 'i18next';
import { useEffect, useMemo, useState, type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { AiLoadRecheck, MetricsRange, MetricsSeries } from '../../api/types';
import { Card } from '../../components/Card';
import { cx } from '../../components/cx';
import { KeyValueList } from '../../components/SidePanel';
import { StatusDot } from '../../components/StatusDot';
import { TimeChart, type ChartSeries } from '../../components/TimeChart';
import { formatDateTime } from '../../time/boxTime';
import { describeError } from '../errors';
import { spanWords } from '../settings/spanWords';
import { RANGE_MS } from './useSystemMetrics';
import { duration, figure } from './systemWords';
import styles from './system.module.css';

/** The series are a point a minute: asked again once a minute. */
export const RECHECK_SERIES_POLL_MS = 60_000;

/** The ring keeps a day of them. */
const KEPT_MS = RANGE_MS['24h'];

/** The series' last `rangeMs`, counted back from its newest point. */
function lastOf(series: MetricsSeries, rangeMs: number): MetricsSeries {
  const keep = Math.min(series.values.length, Math.ceil(rangeMs / series.stepMs));
  const drop = series.values.length - keep;
  return {
    ...series,
    startUnixMs: series.startUnixMs + drop * series.stepMs,
    values: series.values.slice(drop),
  };
}

/** The second look's series, asked now and once a minute. */
function useRecheckSeries(): { series: MetricsSeries[] | null; failed: string | null } {
  const api = useApi();
  const [state, setState] = useState<{ series: MetricsSeries[] | null; failed: string | null }>({
    series: null,
    failed: null,
  });
  useEffect(() => {
    let current = true;
    const ask = () => {
      api.getAiLoadSeries('recheck').then(
        (answer) => {
          if (current) setState({ series: answer.series, failed: null });
        },
        (error: unknown) => {
          if (current) setState((held) => ({ ...held, failed: describeError(error).title }));
        },
      );
    };
    ask();
    const timer = setInterval(ask, RECHECK_SERIES_POLL_MS);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [api]);
  return state;
}

/** The pace is "now" while its newest measured minute is at most this old; older, it is not running. */
export const PACE_FRESH_MS = 5 * 60_000;

/** The newest point a series has measured, and its minute's start; null when it has none. */
function newest(series: MetricsSeries): { value: number; atMs: number } | null {
  for (let i = series.values.length - 1; i >= 0; i--) {
    const value = series.values[i];
    if (value !== null && value !== undefined) {
      return { value, atMs: series.startUnixMs + i * series.stepMs };
    }
  }
  return null;
}

/**
 * What the pace series say: the pace of its newest minute while that is recent ('stale' when it is
 * not running now), and the live frames it caused to be skipped over the day the ring keeps. Null:
 * not measured yet.
 */
interface PaceFacts {
  pace: number | 'stale' | null;
  liveSkips: number | null;
}

function paceOf(series: MetricsSeries[] | null, nowMs: number): PaceFacts {
  const of = (metric: string) => series?.find((each) => each.key === `recheck.${metric}`);
  const pace = of('pace');
  const skips = of('live_skips')?.values;
  const latest = pace ? newest(pace) : null;
  return {
    pace:
      pace === undefined
        ? null
        : latest !== null && nowMs - latest.atMs <= PACE_FRESH_MS
          ? latest.value
          : 'stale',
    liveSkips:
      skips && skips.some((value) => value !== null)
        ? Math.round(skips.reduce<number>((sum, value) => sum + (value ?? 0), 0))
        : null,
  };
}

function paceWords(t: TFunction, pace: PaceFacts['pace']): string {
  if (pace === null) return t('aiLoad.recheck.paceNone');
  if (pace === 'stale') return t('aiLoad.recheck.paceStale');
  return t('aiLoad.recheck.paceValue', { fps: figure(pace) });
}

function facts(t: TFunction, recheck: AiLoadRecheck, nowMs: number, pace: PaceFacts) {
  const count = (value: number) => figure(value);
  return [
    {
      key: 'waiting',
      label: t('aiLoad.recheck.waiting'),
      value: t('aiLoad.recheck.waitingValue', {
        count: recheck.waiting,
        length: spanWords(t, recheck.waitingSeconds),
      }),
    },
    {
      key: 'oldest',
      label: t('aiLoad.recheck.oldest'),
      value:
        recheck.oldestUnixMs === null
          ? t('aiLoad.recheck.none')
          : t('aiLoad.recheck.oldestValue', {
              age: duration(Math.max(0, nowMs - recheck.oldestUnixMs)),
            }),
    },
    { key: 'looked', label: t('aiLoad.recheck.looked'), value: count(recheck.looked) },
    {
      key: 'found',
      label: t('aiLoad.recheck.found'),
      value: t('aiLoad.recheck.foundValue', { count: recheck.found }),
    },
    { key: 'gone', label: t('aiLoad.recheck.gone'), value: count(recheck.footageGone) },
    { key: 'tooMany', label: t('aiLoad.recheck.tooMany'), value: count(recheck.tooMany) },
    { key: 'failed', label: t('aiLoad.recheck.failed'), value: count(recheck.failed) },
    {
      key: 'pace',
      label: t('aiLoad.recheck.pace'),
      value: paceWords(t, pace.pace),
    },
    {
      key: 'liveSkips',
      label: t('aiLoad.recheck.liveSkips'),
      value: pace.liveSkips === null ? t('aiLoad.recheck.paceNone') : count(pace.liveSkips),
    },
  ];
}

/** The line that says it falls behind, in the verdicts' words: a sentence, then its evidence. */
function Behind({ recheck }: { recheck: AiLoadRecheck }): JSX.Element {
  const { t } = useTranslation('core');
  const hours = recheck.behindHours;
  const evidence = [
    recheck.grewBy !== null && recheck.grewBy > 0
      ? t('aiLoad.recheck.behindGrew', { count: recheck.grewBy, hours })
      : null,
    recheck.dropped > 0
      ? t('aiLoad.recheck.behindDropped', { count: recheck.dropped, hours })
      : null,
  ].filter((line) => line !== null);
  return (
    <div className={styles.verdict}>
      <p className={cx(styles.sentence, styles.behind)}>
        <StatusDot tone="warning" />
        <span>{t('aiLoad.recheck.behind')}</span>
      </p>
      {evidence.length > 0 && <p className={styles.evidence}>{evidence.join(' ')}</p>}
    </div>
  );
}

/**
 * System's look at "Look again at skipped moments" while a camera has it on: whether it keeps up
 * (a warning line when it falls behind), what waits and what came of it since its counts began, its
 * pace beside the live cameras and the live frames skipped while it looked, and over the page's
 * range, moments added against moments looked at, the detector's time on it, its pace and the
 * moments waiting. The ring keeps a day, so 7 d shows the last 24 h and says so.
 */
export function RecheckView({
  recheck,
  range,
  nowMs,
}: {
  recheck: AiLoadRecheck | null | undefined;
  range: MetricsRange;
  nowMs: number;
}): JSX.Element | null {
  if (recheck === null || recheck === undefined) return null;
  return <RecheckCard recheck={recheck} range={range} nowMs={nowMs} />;
}

function RecheckCard({
  recheck,
  range,
  nowMs,
}: {
  recheck: AiLoadRecheck;
  range: MetricsRange;
  nowMs: number;
}): JSX.Element {
  const { t } = useTranslation('core');
  const { series, failed } = useRecheckSeries();
  const rangeMs = Math.min(RANGE_MS[range], KEPT_MS);
  const shown = useMemo(
    () => new Map((series ?? []).map((each) => [each.key, lastOf(each, rangeMs)])),
    [series, rangeMs],
  );
  const values = (metric: string) => shown.get(`recheck.${metric}`)?.values ?? [];
  const first = shown.get('recheck.waiting') ?? shown.values().next().value;
  const charts: { key: string; title: string; unit: string; areas: ChartSeries[] }[] = [
    {
      key: 'moments',
      title: t('aiLoad.recheck.chartMoments'),
      unit: '/min',
      areas: [
        { key: 'added', label: t('aiLoad.recheck.added'), color: 4, values: values('added') },
        { key: 'looked', label: t('aiLoad.recheck.lookedAt'), color: 3, values: values('looked') },
      ],
    },
    {
      key: 'detector',
      title: t('aiLoad.recheck.chartDetector'),
      unit: 's/min',
      areas: [
        {
          key: 'detector',
          label: t('aiLoad.recheck.chartDetector'),
          color: 2,
          values: values('detector'),
        },
      ],
    },
    {
      key: 'pace',
      title: t('aiLoad.recheck.chartPace'),
      unit: 'fps',
      areas: [
        { key: 'pace', label: t('aiLoad.recheck.chartPace'), color: 5, values: values('pace') },
      ],
    },
    {
      key: 'waiting',
      title: t('aiLoad.recheck.chartWaiting'),
      unit: '',
      areas: [
        {
          key: 'waiting',
          label: t('aiLoad.recheck.chartWaiting'),
          color: 1,
          values: values('waiting'),
        },
      ],
    },
  ];
  const since =
    recheck.countsSinceUnixMs === null
      ? t('aiLoad.recheck.sinceUnknown')
      : t('aiLoad.recheck.since', { date: formatDateTime(recheck.countsSinceUnixMs) });
  return (
    <Card title={t('aiLoad.recheck.title')}>
      <div className={styles.details}>
        {recheck.behind && <Behind recheck={recheck} />}
        <KeyValueList items={facts(t, recheck, nowMs, paceOf(series, nowMs))} />
        <p className={styles.quiet}>{since}</p>
        {failed !== null && (
          <p role="alert" className={styles.error}>
            {t('aiLoad.seriesFailed', { reason: failed })}
          </p>
        )}
        {range === '7d' && <p className={styles.quiet}>{t('aiLoad.recheck.dayOnly')}</p>}
        {first && (
          <div className={styles.miniCharts}>
            {charts.map((chart) => (
              <Card key={chart.key} title={chart.title}>
                <TimeChart
                  label={t('aiLoad.chartOf', {
                    chart: chart.title,
                    name: t('aiLoad.recheck.title'),
                  })}
                  startMs={first.startUnixMs}
                  stepMs={first.stepMs}
                  areas={chart.areas}
                  leftUnit={chart.unit}
                />
              </Card>
            ))}
          </div>
        )}
      </div>
    </Card>
  );
}
