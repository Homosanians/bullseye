import type { TFunction } from 'i18next';
import { useEffect, useMemo, useState, type JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type {
  AiLoad as AiLoadData,
  AiLoadCamera,
  AiLoadFigure,
  AiLoadSource,
  AiLoadState,
  MetricsSeries,
} from '../../api/types';
import { Card } from '../../components/Card';
import { CellStack } from '../../components/CellStack';
import { KeyValueList } from '../../components/SidePanel';
import { Sparkline } from '../../components/Sparkline';
import { StatusDot, type StatusTone } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { TimeChart, type ChartSeries } from '../../components/TimeChart';
import { useModuleWords } from '../../modules/moduleWords';
import { describeError } from '../errors';
import { LoadFailure } from '../../components/LoadFailure';
import { bytes, figure } from './systemWords';
import styles from './system.module.css';

/** The server samples every 10 s: the card asks as often. */
export const AI_LOAD_POLL_MS = 10_000;

type Translate = TFunction;

/** The rows now, asked every 10 s while the tab shows; a failed ask keeps the last rows and says so. */
export function useAiLoad(): { data: AiLoadData | null; error: unknown } {
  const api = useApi();
  const [state, setState] = useState<{ data: AiLoadData | null; error: unknown }>({
    data: null,
    error: null,
  });
  useEffect(() => {
    let cancelled = false;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const ask = async () => {
      try {
        const data = await api.getAiLoad();
        if (!cancelled) setState({ data, error: null });
      } catch (error: unknown) {
        if (!cancelled) setState((held) => ({ data: held.data, error }));
      }
      if (cancelled || document.visibilityState === 'hidden') return;
      timer = setTimeout(() => void ask(), AI_LOAD_POLL_MS);
    };
    const onVisibility = () => {
      clearTimeout(timer);
      if (document.visibilityState !== 'hidden') void ask();
    };
    void ask();
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      cancelled = true;
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [api]);
  return state;
}

/** A state's dot: working is success, cut off or stuck is danger, loaded or idle is quiet. Far over its usual is a warning. */
export function stateTone(source: AiLoadSource): StatusTone {
  if (source.state === 'failed' || source.state === 'stuck') return 'danger';
  if (source.overUsual) return 'warning';
  if (source.state === 'active') return 'success';
  if (source.state === 'loaded') return 'info';
  return 'neutral';
}

function stateWords(t: Translate, state: AiLoadState | null): string {
  switch (state) {
    case 'active':
      return t('aiLoad.stateActive');
    case 'loaded':
      return t('aiLoad.stateLoaded');
    case 'idle':
      return t('aiLoad.stateIdle');
    case 'failed':
      return t('aiLoad.stateFailed');
    case 'stuck':
      return t('aiLoad.stateStuck');
    default:
      return t('aiLoad.notMeasured');
  }
}

/** A figure, or "Not measured yet". */
function or(t: Translate, value: number | null, words: (v: string) => string): string {
  return value === null || !Number.isFinite(value) ? t('aiLoad.notMeasured') : words(figure(value));
}

function seconds(t: Translate, value: number | null): string {
  return or(t, value, (v) => t('aiLoad.secondsPerMinute', { value: v }));
}

function work(t: Translate, source: AiLoadSource): string {
  return or(t, source.ratePerSecond, (v) =>
    source.rateUnit === 'frames'
      ? t('aiLoad.framesPerSecond', { value: v })
      : t('aiLoad.jobsPerSecond', { value: v }),
  );
}

function perMinute(t: Translate, value: number | null): string {
  return or(t, value, (v) => t('aiLoad.perMinute', { value: v }));
}

/** The state in a cell: its dot, its word, and "far over its usual" in quiet words after it. */
/**
 * The state in a cell: its dot, its word, and "far over its usual" in quiet words after it. A
 * phone's card keeps the line for the name: there the warning dot says it, and its words are read.
 */
function StateCell({
  source,
  compact = false,
}: {
  source: AiLoadSource;
  compact?: boolean;
}): JSX.Element {
  const { t } = useTranslation('core');
  return (
    <span className={styles.loss}>
      <StatusDot tone={stateTone(source)} />
      <span>{stateWords(t, source.state)}</span>
      {source.overUsual && (
        <span className={compact ? styles.loadWordsHidden : styles.cause}>
          {t('aiLoad.overUsual')}
        </span>
      )}
    </span>
  );
}

function Spark({ source }: { source: AiLoadSource }): JSX.Element {
  const { t } = useTranslation('core');
  const now =
    source.cpuSecondsPerMinute === null && source.acceleratorSecondsPerMinute === null
      ? null
      : (source.cpuSecondsPerMinute ?? 0) + (source.acceleratorSecondsPerMinute ?? 0);
  return (
    <Sparkline
      label={t('aiLoad.sparkLabel')}
      values={source.spark}
      summary={or(t, now, (v) => t('aiLoad.sparkNow', { value: v }))}
      color={source.kind === 'detector' ? 2 : 1}
    />
  );
}

/** "Not measured yet" on one line, which every figure cell reads while the AI service is away. */
const FIGURE_COLUMN = 128;

function columns(t: Translate): TableColumn<AiLoadSource>[] {
  return [
    { key: 'name', header: t('aiLoad.module'), width: 160, render: (s) => s.name },
    {
      key: 'state',
      header: t('aiLoad.state'),
      width: 240,
      render: (s) => <StateCell source={s} />,
    },
    {
      key: 'cpu',
      header: t('aiLoad.cpu'),
      info: t('aiLoad.info'),
      width: FIGURE_COLUMN,
      render: (s) => seconds(t, s.cpuSecondsPerMinute),
    },
    {
      key: 'accelerator',
      header: t('aiLoad.accelerator'),
      width: FIGURE_COLUMN,
      render: (s) => seconds(t, s.acceleratorSecondsPerMinute),
    },
    {
      key: 'memory',
      header: t('aiLoad.memory'),
      width: FIGURE_COLUMN,
      render: (s) => (s.memoryBytes === null ? t('aiLoad.notMeasured') : bytes(s.memoryBytes)),
    },
    { key: 'work', header: t('aiLoad.work'), width: FIGURE_COLUMN, render: (s) => work(t, s) },
    {
      key: 'skipped',
      header: t('aiLoad.skipped'),
      width: FIGURE_COLUMN,
      render: (s) => perMinute(t, s.skippedPerMinute),
    },
    { key: 'day', header: t('aiLoad.day'), width: 160, render: (s) => <Spark source={s} /> },
  ];
}

/** A module's own figure in its unit: a counter is its rate a second. */
function ownValue(t: Translate, own: AiLoadFigure): string {
  return or(t, own.value, (v) => {
    if (own.kind === 'counter' || own.unit === 'per_second')
      return t('aiLoad.perSecond', { value: v });
    if (own.unit === 'ms') return t('aiLoad.milliseconds', { value: v });
    if (own.unit === 'percent') return t('aiLoad.percent', { value: v });
    if (own.unit === 'bytes' && own.value !== null) return bytes(own.value);
    return v;
  });
}

/**
 * The module's own words for its figure: a key of its text catalog (the namespace is its id), its
 * id while that catalog has none. Module keys come from the manifest, so they are not literals.
 */
function useOwnLabel(module: string): (own: AiLoadFigure) => string {
  const words = useModuleWords([module]);
  // A key the catalog lacks reads as the figure's id.
  return (own) => words(module, own.label) ?? own.id;
}

/** The facts an open row adds to its cells. */
function facts(t: Translate, source: AiLoadSource, label: (own: AiLoadFigure) => string) {
  const items: { key: string; label: string; value: string }[] = [];
  if (source.stuckSinceUnixMs !== null) {
    const time = new Date(source.stuckSinceUnixMs).toLocaleTimeString(undefined, {
      hour: '2-digit',
      minute: '2-digit',
    });
    items.push({ key: 'stuck', label: t('aiLoad.state'), value: t('aiLoad.stuckSince', { time }) });
  }
  if (source.kind === 'detector') {
    items.push(
      {
        key: 'busy',
        label: t('aiLoad.skippedBusy'),
        value: perMinute(t, source.skippedBusyPerMinute),
      },
      {
        key: 'rate',
        label: t('aiLoad.skippedRate'),
        value: perMinute(t, source.skippedRatePerMinute),
      },
      {
        key: 'frame',
        label: t('aiLoad.frameTime'),
        value: or(t, source.jobMsP50, (v) => t('aiLoad.milliseconds', { value: v })),
      },
    );
  } else {
    items.push(
      // Of its CPU and accelerator, the work asked for on old footage (catch-up, re-index): shown, never judged against its usual.
      {
        key: 'background',
        label: t('aiLoad.oldFootage'),
        value: seconds(t, source.backgroundSecondsPerMinute ?? null),
      },
      {
        key: 'waiting',
        label: t('aiLoad.waiting'),
        value:
          source.queue === null
            ? t('aiLoad.notMeasured')
            : t('aiLoad.waitingJobs', { count: source.queue }),
      },
      {
        key: 'time',
        label: t('aiLoad.jobTime'),
        value:
          source.jobMsP50 === null || source.jobMsP95 === null
            ? t('aiLoad.notMeasured')
            : t('aiLoad.jobTimeValue', {
                typical: figure(source.jobMsP50),
                slowest: figure(source.jobMsP95),
              }),
      },
      { key: 'errors', label: t('aiLoad.errors'), value: perMinute(t, source.errorsPerMinute) },
      {
        key: 'restarts',
        label: t('aiLoad.restarts'),
        value: source.restarts === null ? t('aiLoad.notMeasured') : figure(source.restarts),
      },
    );
  }
  for (const own of source.figures)
    items.push({ key: `own.${own.id}`, label: label(own), value: ownValue(t, own) });
  return items;
}

interface Chart {
  key: string;
  title: string;
  unit: string;
  areas: ChartSeries[];
  stacked?: boolean;
}

/**
 * The open row's charts: load (CPU and accelerator stacked), a module's work on old footage (a part of that load, so a chart of its
 * own and never stacked on it), work, skipped, job time, then each own figure.
 */
function chartsOf(
  t: Translate,
  source: AiLoadSource,
  series: Map<string, MetricsSeries>,
  label: (own: AiLoadFigure) => string,
): Chart[] {
  const values = (metric: string) => series.get(`${source.id}.${metric}`)?.values ?? [];
  const oldFootage: Chart[] =
    source.kind === 'module'
      ? [
          {
            key: 'background',
            title: t('aiLoad.oldFootage'),
            unit: 's/min',
            areas: [
              {
                key: 'background',
                label: t('aiLoad.oldFootage'),
                color: 2,
                values: values('background'),
              },
            ],
          },
        ]
      : [];
  const charts: Chart[] = [
    {
      key: 'load',
      title: t('aiLoad.chartLoad'),
      unit: 's/min',
      stacked: true,
      areas: [
        { key: 'cpu', label: t('aiLoad.cpu'), color: 1, values: values('cpu') },
        {
          key: 'accelerator',
          label: t('aiLoad.accelerator'),
          color: 2,
          values: values('accelerator'),
        },
      ],
    },
    ...oldFootage,
    {
      key: 'work',
      title: t('aiLoad.chartWork'),
      unit: source.rateUnit === 'frames' ? 'frames/s' : 'jobs/s',
      areas: [{ key: 'rate', label: t('aiLoad.work'), color: 3, values: values('rate') }],
    },
    {
      key: 'skipped',
      title: t('aiLoad.chartSkipped'),
      unit: '/min',
      areas:
        source.kind === 'detector'
          ? [
              {
                key: 'busy',
                label: t('aiLoad.skippedBusy'),
                color: 4,
                values: values('skipped_busy'),
              },
              {
                key: 'rate',
                label: t('aiLoad.skippedRate'),
                color: 5,
                values: values('skipped_rate'),
              },
            ]
          : [{ key: 'skipped', label: t('aiLoad.skipped'), color: 4, values: values('skipped') }],
    },
    {
      key: 'time',
      title: source.kind === 'detector' ? t('aiLoad.frameTime') : t('aiLoad.chartJobTime'),
      unit: 'ms',
      areas:
        source.kind === 'detector'
          ? [{ key: 'p50', label: t('aiLoad.frameTime'), color: 1, values: values('p50') }]
          : [
              { key: 'p95', label: t('aiLoad.slowest'), color: 5, values: values('p95') },
              { key: 'p50', label: t('aiLoad.typical'), color: 1, values: values('p50') },
            ],
    },
  ];
  for (const own of source.figures) {
    charts.push({
      key: `own.${own.id}`,
      title: label(own),
      unit:
        own.kind === 'counter' || own.unit === 'per_second'
          ? '/s'
          : own.unit === 'ms'
            ? 'ms'
            : own.unit === 'percent'
              ? '%'
              : own.unit === 'bytes'
                ? 'B'
                : '',
      areas: [{ key: own.id, label: label(own), color: 3, values: values(`own.${own.id}`) }],
    });
  }
  return charts;
}

/** A count of the shadow confirm rule: tracks a minute, and under it the running total since the camera's analysis started. */
function shadowCell(t: Translate, aMinute: number | null, total: number | null): JSX.Element {
  return (
    <CellStack
      value={perMinute(t, aMinute)}
      detail={total === null ? undefined : t('aiLoad.sinceStart', { count: total })}
    />
  );
}

function CameraTable({ cameras }: { cameras: readonly AiLoadCamera[] }): JSX.Element {
  const { t } = useTranslation('core');
  const cameraColumns: TableColumn<AiLoadCamera>[] = [
    { key: 'name', header: t('aiLoad.camera'), width: 160, render: (c) => c.name },
    {
      key: 'analysed',
      header: t('aiLoad.analysed'),
      width: FIGURE_COLUMN,
      render: (c) => or(t, c.analysedPerSecond, (v) => t('aiLoad.framesPerSecond', { value: v })),
    },
    {
      key: 'busy',
      header: t('aiLoad.skippedBusy'),
      width: 176,
      render: (c) => perMinute(t, c.skippedBusyPerMinute),
    },
    {
      key: 'rate',
      header: t('aiLoad.skippedRate'),
      width: 176,
      render: (c) => perMinute(t, c.skippedRatePerMinute),
    },
    {
      key: 'shadowEarly',
      header: t('aiLoad.shadowEarly'),
      info: t('aiLoad.shadowEarlyInfo'),
      group: t('aiLoad.shadowGroup'),
      width: 128,
      render: (c) => shadowCell(t, c.shadowEarlyPerMinute, c.shadowEarlyTotal),
    },
    {
      key: 'shadowRescued',
      header: t('aiLoad.shadowRescued'),
      info: t('aiLoad.shadowRescuedInfo'),
      group: t('aiLoad.shadowGroup'),
      width: 128,
      render: (c) => shadowCell(t, c.shadowRescuedPerMinute, c.shadowRescuedTotal),
    },
  ];
  return (
    <Table
      label={t('aiLoad.cameras')}
      columns={cameraColumns}
      rows={cameras}
      rowKey={(c) => c.id}
    />
  );
}

/** An open row: its other facts and its own figures, the detector's cameras, then its charts over the day. */
export function AiLoadDetails({ source }: { source: AiLoadSource }): JSX.Element {
  const { t } = useTranslation('core');
  const api = useApi();
  const label = useOwnLabel(source.id);
  const [series, setSeries] = useState<MetricsSeries[] | null>(null);
  const [failed, setFailed] = useState<{ error: unknown } | null>(null);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    api.getAiLoadSeries(source.id).then(
      (answer) => {
        if (!current) return;
        setSeries(answer.series);
        setFailed(null);
      },
      (error: unknown) => {
        if (current) setFailed({ error });
      },
    );
    return () => {
      current = false;
    };
  }, [api, source.id, attempt]);
  const map = useMemo(() => new Map((series ?? []).map((each) => [each.key, each])), [series]);
  const charts = chartsOf(t, source, map, label);
  const first = series?.[0];
  return (
    <div className={styles.details}>
      <KeyValueList items={facts(t, source, label)} />
      {source.kind === 'detector' && source.cameras.length > 0 && (
        <CameraTable cameras={source.cameras} />
      )}
      {failed !== null && (
        <LoadFailure
          quiet
          error={failed.error}
          onRetry={() => {
            setAttempt((count) => count + 1);
          }}
        >
          <p role="alert" className={styles.error}>
            {t('aiLoad.seriesFailed', { reason: describeError(failed.error).title })}
          </p>
        </LoadFailure>
      )}
      {first && (
        <div className={styles.miniCharts}>
          {charts.map((chart) => (
            <Card key={chart.key} title={chart.title}>
              <TimeChart
                label={t('aiLoad.chartOf', { chart: chart.title, name: source.name })}
                startMs={first.startUnixMs}
                stepMs={first.stepMs}
                areas={chart.areas}
                stacked={chart.stacked}
                leftUnit={chart.unit}
              />
            </Card>
          ))}
        </div>
      )}
    </div>
  );
}

/** A phone's row: a card with its name and state on the button that opens it, its load figures and its day. */
function SourceCard({
  source,
  open,
  onToggle,
}: {
  source: AiLoadSource;
  open: boolean;
  onToggle: () => void;
}): JSX.Element {
  const { t } = useTranslation('core');
  return (
    <Card>
      <button type="button" className={styles.cardToggle} aria-expanded={open} onClick={onToggle}>
        <span className={styles.cardName}>{source.name}</span>
        <StateCell source={source} compact />
      </button>
      <KeyValueList
        items={[
          { key: 'cpu', label: t('aiLoad.cpu'), value: seconds(t, source.cpuSecondsPerMinute) },
          {
            key: 'accelerator',
            label: t('aiLoad.accelerator'),
            value: seconds(t, source.acceleratorSecondsPerMinute),
          },
          { key: 'work', label: t('aiLoad.work'), value: work(t, source) },
        ]}
      />
      <Spark source={source} />
      {open && <AiLoadDetails source={source} />}
    </Card>
  );
}

/**
 * System's AI load: a row for the detector and each module, its state at a glance (a dot and a word),
 * its CPU, accelerator, memory, work and skipped figures, and its day as a sparkline. A row opens onto
 * its other facts, the module's own figures and its charts over the day. On a phone, a card a row.
 */
export function AiLoadView({
  data,
  error,
  layout,
}: {
  data: AiLoadData | null;
  error: unknown;
  layout: 'phone' | 'tablet' | 'wide';
}): JSX.Element | null {
  const { t } = useTranslation('core');
  const [openKey, setOpenKey] = useState<string | null>(null);
  const toggle = (key: string) => {
    setOpenKey((current) => (current === key ? null : key));
  };
  const cols = useMemo(() => columns(t), [t]);
  if (data === null && error === null) return null;
  const sources = data?.sources ?? [];
  const away = sources.length > 0 && sources.every((source) => source.state === null);
  return (
    <Card title={t('aiLoad.title')}>
      {error !== null && (
        // Asked every 10 s: the rows come back by themselves when the box answers.
        <LoadFailure quiet error={error} onRetry={() => undefined}>
          <p role="alert" className={styles.error}>
            {t('aiLoad.loadFailed', { reason: describeError(error).title })}
          </p>
        </LoadFailure>
      )}
      {away && <p className={styles.quiet}>{t('aiLoad.notAnswering')}</p>}
      {layout === 'phone' ? (
        <ul className={styles.cameraCards}>
          {sources.map((source) => (
            <li key={source.id}>
              <SourceCard
                source={source}
                open={openKey === source.id}
                onToggle={() => {
                  toggle(source.id);
                }}
              />
            </li>
          ))}
        </ul>
      ) : (
        <Table
          label={t('aiLoad.title')}
          columns={cols}
          rows={sources}
          rowKey={(source) => source.id}
          expansion={{
            openKey,
            onToggle: toggle,
            label: (source) => source.name,
            fitVisible: true,
            render: (source) => <AiLoadDetails source={source} />,
          }}
        />
      )}
    </Card>
  );
}
