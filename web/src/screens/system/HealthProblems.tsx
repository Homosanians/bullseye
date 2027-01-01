import type { TFunction } from 'i18next';
import { History as HistoryIcon, ShieldCheck } from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState, type JSX } from 'react';
import { countOf } from '../../components/TitleCount';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { BoxEventModel, EventSeverity, HealthProblem } from '../../api/types';
import { Button } from '../../components/Button';
import { Card } from '../../components/Card';
import { EmptyState } from '../../components/EmptyState';
import { ErrorBlock } from '../../components/ErrorBlock';
import { LoadFailure } from '../../components/LoadFailure';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { StatusDot } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { compareKinds, kindLabel } from '../../events/eventWords';
import { useModules } from '../../modules/useModules';
import { useLiveEventQuery } from '../../events/liveEvents';
import { formatClock, formatDate, formatDateTime, useBoxFormat } from '../../time/boxTime';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { describeError } from '../errors';
import {
  activeLine,
  costWords,
  severityTone,
  severityWords,
  spanWords,
} from './healthProblemWords';
import styles from './system.module.css';

/** How often the active list is read again: as often as the top bar's health indicator. */
export const HEALTH_PROBLEMS_POLL_MS = 15_000;

/** History's first rows, and how many more each Load more shows (far too many rows at once). */
const HISTORY_PAGE = 5;

const MINUTE_MS = 60_000;

type Range = 'day' | 'week' | 'month';
type SeverityChoice = 'all' | 'error' | 'warning';

const RANGE_MS: Record<Range, number> = {
  day: 24 * 60 * MINUTE_MS,
  week: 7 * 24 * 60 * MINUTE_MS,
  month: 30 * 24 * 60 * MINUTE_MS,
};

/** Every value of the camera and kind filters: none chosen. */
const ANY = '';

/**
 * Kinds History leaves out unless one is chosen: entries kept for a camera's log, not problems. A
 * corrected camera clock: Bullseye corrects it itself, and its kind in the
 * list still finds it.
 */
const LOG_ONLY_KINDS: readonly string[] = ['camera_clock_rate_corrected'];
/** The wait after a system event before the history's first page is read again (a burst is one read). */
const HISTORY_REFRESH_MS = 500;

/** Whether the history's choice shows this event: its camera, its kind (or any but the log's own), its severity. */
function shownBy(
  event: BoxEventModel,
  camera: string,
  kind: string,
  severity: SeverityChoice,
): boolean {
  if (camera !== ANY && event.cameraId !== camera) return false;
  if (kind === ANY ? LOG_ONLY_KINDS.includes(event.kind) : event.kind !== kind) return false;
  return severity === 'all' || event.severity === severity;
}

/** The clock, read again once a minute so that "For 40 min" moves on by itself. */
function useMinuteClock(): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => {
      setNow(Date.now());
    }, MINUTE_MS);
    return () => {
      clearInterval(timer);
    };
  }, []);
  return now;
}

/** The cameras' names by id, and the server kinds the log holds, for the rows and the filters. */
function useNamesAndKinds(): { names: ReadonlyMap<string, string>; kinds: readonly string[] } {
  const api = useApi();
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  const [kinds, setKinds] = useState<readonly string[]>([]);
  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setNames(new Map(devices.map((device) => [device.id, device.name])));
      },
      () => undefined,
    );
    api.listEventKinds().then(
      (all) => {
        if (current) {
          setKinds(
            all
              .filter((kind) => kind.source === 'system')
              .sort(compareKinds)
              .map((kind) => kind.kind),
          );
        }
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);
  return { names, kinds };
}

/**
 * System, Health (design-system/patterns/system.md, Health): the problems that hold now on top,
 * each with its severity, camera, words, how long it has lasted and what it lost, a warning with
 * its Dismiss; then the History of the server's events, filtered by camera, problem, severity and
 * time. Admins only, as the page's figures are.
 */
export function HealthProblems(): JSX.Element {
  const { names, kinds } = useNamesAndKinds();
  // An AI module's problem is of a module, named by its id as a camera's is by the camera's.
  const all = useModules();
  const modules = useMemo<ReadonlyMap<string, string>>(
    () => new Map(all.map((each) => [each.id, each.name])),
    [all],
  );
  return (
    <>
      <ActiveProblems names={names} modules={modules} />
      <ProblemHistory names={names} kinds={kinds} modules={modules} />
    </>
  );
}

function ActiveProblems({
  names,
  modules,
}: {
  names: ReadonlyMap<string, string>;
  modules: ReadonlyMap<string, string>;
}): JSX.Element {
  const api = useApi();
  const { t } = useTranslation('core');
  const now = useMinuteClock();
  const [problems, setProblems] = useState<readonly HealthProblem[] | null>(null);
  const [failed, setFailed] = useState<{ error: unknown } | null>(null);
  const [dismissing, setDismissing] = useState<ReadonlySet<string>>(new Set());
  const [attempt, setAttempt] = useState(0);

  // Only the newest read is drawn: a poll sent before a dismiss never brings its row back.
  const sent = useRef(0);
  const load = useCallback(() => {
    const asked = ++sent.current;
    return api.getHealthProblems().then(
      (answer) => {
        if (asked !== sent.current) return;
        setProblems(answer);
        setFailed(null);
      },
      (error: unknown) => {
        if (asked === sent.current) setFailed({ error });
      },
    );
  }, [api]);

  useEffect(() => {
    void load();
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') void load();
    }, HEALTH_PROBLEMS_POLL_MS);
    return () => {
      clearInterval(timer);
    };
  }, [load, attempt]);

  const dismiss = useCallback(
    async (id: string) => {
      setDismissing((held) => new Set(held).add(id));
      // A read already on its way may predate the dismiss: it is not drawn.
      sent.current++;
      try {
        await api.dismissProblem(id);
        // The row leaves at once; the next read confirms it.
        setProblems(
          (held) =>
            held?.map((row) => (row.event.id === id ? { ...row, dismissed: true } : row)) ?? held,
        );
      } catch {
        // Ended or grown into an error meanwhile (404, 409), or not sent at all: the list as it is
        // now says so, read again below; the button is enabled again.
      } finally {
        setDismissing((held) => {
          const next = new Set(held);
          next.delete(id);
          return next;
        });
        void load();
      }
    },
    [api, load],
  );

  const shown = problems?.filter((row) => !row.dismissed) ?? [];
  return (
    <Card
      title={t('healthProblems.title')}
      // How many hold now, once read: never a count before the first answer, and none at all
      // while nothing is wrong ("Health", not "Health 0").
      {...(problems === null ? {} : { count: shown.length })}
      hideZero
    >
      {failed !== null ? (
        <LoadFailure
          quiet={problems !== null}
          error={failed.error}
          onRetry={() => {
            setAttempt((count) => count + 1);
          }}
        >
          <ErrorBlock
            title={t('healthProblems.loadFailed')}
            detail={describeError(failed.error).title}
          >
            <Button
              onClick={() => {
                setAttempt((count) => count + 1);
              }}
            >
              {t('loadFailure.tryAgain')}
            </Button>
          </ErrorBlock>
        </LoadFailure>
      ) : null}
      {problems === null ? (
        failed === null && (
          <SkeletonGroup label={t('healthProblems.active')}>
            <Skeleton height={48} />
          </SkeletonGroup>
        )
      ) : shown.length === 0 ? (
        <EmptyState icon={ShieldCheck}>{t('healthProblems.nothing')}</EmptyState>
      ) : (
        <ul className={styles.problems} aria-label={t('healthProblems.active')}>
          {shown.map((row) => (
            <ActiveRow
              key={row.event.id}
              row={row}
              name={cameraName(t, row.event, names, modules)}
              now={now}
              busy={dismissing.has(row.event.id)}
              onDismiss={dismiss}
            />
          ))}
        </ul>
      )}
    </Card>
  );
}

function cameraName(
  t: TFunction,
  event: BoxEventModel,
  names: ReadonlyMap<string, string>,
  modules: ReadonlyMap<string, string>,
): string {
  if (event.moduleId !== undefined) return modules.get(event.moduleId) ?? event.moduleId;
  if (event.cameraId === null) return t('healthProblems.server');
  return names.get(event.cameraId) ?? event.cameraId;
}

function ActiveRow({
  row,
  name,
  now,
  busy,
  onDismiss,
}: {
  row: HealthProblem;
  name: string;
  now: number;
  busy: boolean;
  onDismiss: (id: string) => Promise<void>;
}): JSX.Element {
  const { t } = useTranslation('core');
  const { event } = row;
  const health = event.count !== undefined;
  return (
    <li className={styles.problem}>
      <StatusDot
        tone={severityTone(event.severity)}
        label={severityWords(t, event.severity)}
        className={styles.problemDot}
      />
      <ProblemWords
        name={name}
        kind={event.kind}
        message={event.message}
        line={activeLine(t, now - Date.parse(event.start), row.count, row.lostSeconds, health)}
      />
      {event.severity !== 'error' && (
        <Button
          variant="secondary"
          busy={busy}
          aria-label={t('healthProblems.dismissNamed', {
            problem: `${name}, ${kindLabel(event.kind)}`,
          })}
          onClick={() => {
            void onDismiss(event.id);
          }}
        >
          {t('healthProblems.dismiss')}
        </Button>
      )}
    </li>
  );
}

/** A problem's words: the camera and the kind, the server's sentence, then the muted facts. */
function ProblemWords({
  name,
  kind,
  message,
  line,
}: {
  name: string;
  kind: string;
  message: string;
  line: string;
}): JSX.Element {
  return (
    <div className={styles.problemWords}>
      <span className={styles.problemTitle}>
        <span className={styles.problemCamera}>{name}</span>, {kindLabel(kind)}
      </span>
      <span className={styles.problemMessage}>{message}</span>
      <span className={styles.problemLine}>{line}</span>
    </div>
  );
}

/** History on a phone: a row per event, as the active list draws them, its times and cost in the muted line. */
function HistoryList({
  rows,
  names,
  modules,
}: {
  rows: readonly BoxEventModel[];
  names: ReadonlyMap<string, string>;
  modules: ReadonlyMap<string, string>;
}): JSX.Element {
  const { t } = useTranslation('core');
  return (
    <ul className={styles.problems} aria-label={t('healthProblems.history')}>
      {rows.map((row) => (
        <li key={row.id} className={styles.problem}>
          <StatusDot
            tone={severityTone(row.severity)}
            label={severityWords(t, row.severity)}
            className={styles.problemDot}
          />
          <ProblemWords
            name={cameraName(t, row, names, modules)}
            kind={row.kind}
            message={row.message}
            line={historyLine(t, row)}
          />
        </li>
      ))}
    </ul>
  );
}

/** "Nov 23, 10:48 AM to 11:00 AM, 12 min, 3 drops, 12 min lost"; "Since â€¦" while it goes on. */
function historyLine(t: TFunction, row: BoxEventModel): string {
  const start = formatDateTime(row.start);
  const end =
    row.end === null
      ? null
      : sameDay(row.start, row.end)
        ? formatClock(row.end)
        : formatDateTime(row.end);
  const lasted = spanWords(
    t,
    (row.end === null ? Date.now() : Date.parse(row.end)) - Date.parse(row.start),
  );
  const when =
    end === null ? t('healthProblems.since', { start }) : t('healthProblems.span', { start, end });
  return [when, lasted, costWords(t, row.count, row.lostSeconds)]
    .filter((part) => part !== null)
    .join(', ');
}

function sameDay(a: string, b: string): boolean {
  return formatDate(a) === formatDate(b);
}

function ProblemHistory({
  names,
  kinds,
  modules,
}: {
  names: ReadonlyMap<string, string>;
  kinds: readonly string[];
  modules: ReadonlyMap<string, string>;
}): JSX.Element {
  const { t } = useTranslation('core');
  useBoxFormat();
  const phone = useMediaQuery(PHONE_QUERY);
  const [camera, setCamera] = useState(ANY);
  const [kind, setKind] = useState(ANY);
  const [severity, setSeverity] = useState<SeverityChoice>('all');
  const [range, setRange] = useState<Range>('day');
  const [attempt, setAttempt] = useState(0);
  // The choice whose Load more is on its way: a newer choice's button never waits on it.
  const [more, setMore] = useState<string | null>(null);

  const query = useMemo(
    () => ({
      source: 'system',
      ...(camera === ANY ? {} : { camera }),
      ...(kind === ANY ? { notKind: LOG_ONLY_KINDS } : { kind }),
      ...(severity === 'all' ? {} : { severity: [severity] as EventSeverity[] }),
      // One row past the page, so the button is there only when something is left.
      limit: HISTORY_PAGE + 1,
    }),
    [camera, kind, severity],
  );
  // What is shown belongs to one choice: an answer for an older one is never drawn under a newer.
  const key = JSON.stringify([query, range, attempt]);
  const [loaded, setLoaded] = useState<HistoryPage | null>(null);
  const [failed, setFailed] = useState<{ key: string; error: unknown } | null>(null);

  /**
   * Read through the shared live hook: a system event the server sends while the history is open
   * (a new problem, or the end of one), and the socket or the server coming back, read the first
   * page again in place, without a blank.
   */
  const [heard, setHeard] = useState(0);
  const hearing = useRef<ReturnType<typeof setTimeout> | null>(null);
  const reader = useLiveEventQuery({
    enabled: true,
    onEvent: (event) => {
      // Only what the history shows now; a burst is one read.
      if (event.source !== 'system' || !shownBy(event, camera, kind, severity)) return;
      if (hearing.current !== null) return;
      hearing.current = setTimeout(() => {
        hearing.current = null;
        setHeard((count) => count + 1);
      }, HISTORY_REFRESH_MS);
    },
    onResync: () => {
      setHeard((count) => count + 1);
    },
  });
  useEffect(
    () => () => {
      if (hearing.current !== null) clearTimeout(hearing.current);
    },
    [],
  );

  // A new choice reads the first page again, from the range's start up to now.
  useEffect(() => {
    let current = true;
    const from = new Date(Date.now() - RANGE_MS[range]).toISOString();
    reader.eventsPage({ ...query, from }).then(
      (page) => {
        if (current) setLoaded({ key, from, ...pageOf(page.items, page.next) });
      },
      (error: unknown) => {
        if (current) setFailed({ key, error });
      },
    );
    return () => {
      current = false;
    };
    // `heard`: the server said something new, or came back.
  }, [reader, key, query, range, heard]);

  const page = loaded?.key === key ? loaded : null;
  const failure = failed?.key === key ? failed : null;
  const rows = page?.rows ?? null;
  const next = page?.next ?? null;

  const showMore = useCallback(() => {
    if (page === null || page.next === null) return;
    setMore(page.key);
    reader
      .eventsPage({ ...query, from: page.from, before: page.next })
      .then(
        // Only onto the page it was asked for: a late answer never replaces a newer choice's page.
        (answer) => {
          setLoaded((held) => {
            if (held?.key !== page.key) return held;
            const shown = pageOf(answer.items, answer.next);
            return { ...held, rows: [...held.rows, ...shown.rows], next: shown.next };
          });
        },
        (error: unknown) => {
          // Never in place of a newer choice's own failure.
          setFailed((held) =>
            held !== null && held.key !== page.key ? held : { key: page.key, error },
          );
        },
      )
      .finally(() => {
        setMore((held) => (held === page.key ? null : held));
      });
  }, [reader, page, query]);

  const columns = useMemo<TableColumn<BoxEventModel>[]>(
    () => [
      {
        key: 'severity',
        header: t('healthProblems.severity'),
        hideHeader: true,
        kind: 'dot',
        render: (row) => (
          <StatusDot tone={severityTone(row.severity)} label={severityWords(t, row.severity)} />
        ),
      },
      {
        key: 'problem',
        header: t('healthProblems.kind'),
        minWidth: 200,
        render: (row) => (
          <span title={row.message}>
            {cameraName(t, row, names, modules)}, {kindLabel(row.kind)}
          </span>
        ),
      },
      {
        key: 'started',
        header: t('healthProblems.started'),
        width: 170,
        render: (row) => formatDateTime(row.start),
      },
      {
        key: 'ended',
        header: t('healthProblems.ended'),
        width: 170,
        render: (row) =>
          row.end === null ? (
            <span className={styles.quiet}>{t('healthProblems.ongoing')}</span>
          ) : (
            formatDateTime(row.end)
          ),
      },
      {
        key: 'lasted',
        header: t('healthProblems.lasted'),
        width: 110,
        render: (row) =>
          spanWords(
            t,
            (row.end === null ? Date.now() : Date.parse(row.end)) - Date.parse(row.start),
          ),
      },
      {
        key: 'cost',
        header: t('healthProblems.cost'),
        width: 190,
        render: (row) => costWords(t, row.count, row.lostSeconds) ?? '',
      },
    ],
    [names, modules, t],
  );

  const cameraOptions = useMemo(
    () => [
      { value: ANY, label: t('healthProblems.allCameras') },
      ...[...names]
        .sort((a, b) => a[1].localeCompare(b[1]))
        .map(([id, name]) => ({ value: id, label: name })),
    ],
    [names, t],
  );
  const kindOptions = useMemo(
    () => [
      { value: ANY, label: t('healthProblems.allKinds') },
      ...kinds.map((value) => ({ value, label: kindLabel(value) })),
    ],
    [kinds, t],
  );

  return (
    <Card
      title={t('healthProblems.history')}
      // The rows shown, with a "+" while Load more has more to bring.
      {...(rows === null ? {} : { count: countOf(rows.length, next !== null) })}
    >
      <div className={styles.historyFilters}>
        <Select
          label={t('healthProblems.camera')}
          hideLabel
          options={cameraOptions}
          value={camera}
          onChange={(change) => {
            setCamera(change.target.value);
          }}
        />
        <Select
          label={t('healthProblems.kind')}
          hideLabel
          options={kindOptions}
          value={kind}
          onChange={(change) => {
            setKind(change.target.value);
          }}
        />
        <SegmentedControl<SeverityChoice>
          label={t('healthProblems.severity')}
          options={[
            { value: 'all', label: t('healthProblems.allSeverities') },
            { value: 'error', label: t('healthProblems.errors') },
            { value: 'warning', label: t('healthProblems.warnings') },
          ]}
          value={severity}
          onChange={setSeverity}
        />
        <SegmentedControl<Range>
          label={t('healthProblems.range')}
          options={[
            { value: 'day', label: t('healthProblems.day') },
            { value: 'week', label: t('healthProblems.week') },
            { value: 'month', label: t('healthProblems.month') },
          ]}
          value={range}
          onChange={setRange}
        />
      </div>
      {failure !== null && (
        <LoadFailure
          error={failure.error}
          onRetry={() => {
            setAttempt((count) => count + 1);
          }}
        >
          <ErrorBlock
            title={t('healthProblems.historyFailed')}
            detail={describeError(failure.error).title}
          >
            <Button
              onClick={() => {
                setAttempt((count) => count + 1);
              }}
            >
              {t('loadFailure.tryAgain')}
            </Button>
          </ErrorBlock>
        </LoadFailure>
      )}
      {rows === null ? (
        failure === null && (
          <SkeletonGroup label={t('healthProblems.history')}>
            <Skeleton height={160} />
          </SkeletonGroup>
        )
      ) : (
        <>
          {rows.length === 0 ? (
            <EmptyState icon={HistoryIcon}>{t('healthProblems.historyEmpty')}</EmptyState>
          ) : phone ? (
            <HistoryList rows={rows} names={names} modules={modules} />
          ) : (
            <Table
              label={t('healthProblems.history')}
              columns={columns}
              rows={rows}
              rowKey={(row) => row.id}
            />
          )}
          {next !== null && (
            <div className={styles.more}>
              {/* eslint-disable-next-line bullseye/saving-fields -- It reads more; the filters stay. */}
              <Button variant="secondary" waiting={more === key} onClick={showMore}>
                {t('healthProblems.loadMore')}
              </Button>
            </div>
          )}
        </>
      )}
    </Card>
  );
}

/** A page of History as shown: the choice it answers, where it starts, its rows and where the next page starts. */
interface HistoryPage {
  key: string;
  from: string;
  rows: readonly BoxEventModel[];
  next: string | null;
}

/**
 * The rows a page shows and where the next starts: past a page's worth, the page and its last row;
 * a short page the server cut, its `next`; otherwise the end.
 */
function pageOf(
  items: readonly BoxEventModel[],
  next: string | undefined,
): { rows: readonly BoxEventModel[]; next: string | null } {
  if (items.length > HISTORY_PAGE) {
    const rows = items.slice(0, HISTORY_PAGE);
    return { rows, next: rows[rows.length - 1]?.id ?? null };
  }
  return { rows: items, next: next ?? null };
}
