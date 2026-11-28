import type { TFunction } from 'i18next';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import {
  PROBLEM_MODULE_OFF,
  type ModuleInfo,
  type ReindexJob,
  type ReindexStale,
  type StartReindexRequest,
} from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { CheckboxTree } from '../../components/CheckboxTree';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures, type SaveFailure } from '../../components/saveFailure';
import { SettingGroup } from '../../components/SettingRow';
import { LoadFailure } from '../../components/LoadFailure';
import { KeyValueList } from '../../components/SidePanel';
import { Select } from '../../components/Select';
import { Table, type TableColumn } from '../../components/Table';
import fieldStyles from '../../components/TextInput.module.css';
import { DETECTION } from '../../modules/detection/detection';
import { isModuleOn } from '../../modules/useModules';
import { useBoxFormat } from '../../time/boxTime';
import { describeError } from '../errors';
import { rangeOf, type EventRange } from '../search/searchAddress';
import { searchZone } from '../search/searchZone';
import { rangeWords, TimeMenu } from '../search/TimeMenu';
import { TIER2_POLL_MS } from './ModulesBudget';
import screenStyles from '../screens.module.css';
import styles from './intelligence.module.css';

/*
 * Re-analyse footage (1f D15): an administrator picks a module, its cameras and a span of time, reads what will
 * happen, and starts it. The runs are listed with their progress and state, those still going
 * first, then the finished newest first a page at a time with Load more; a running one can be
 * cancelled. The box takes one camera or all of them per run: some cameras start a run each.
 */

type T = TFunction;

const ALL_CAMERAS = 'reindex:all-cameras';
const HOUR_MS = 3_600_000;

/**
 * The modules whose footage can be analysed again: the tier-2 ones that are on as the box says,
 * licensed and available (a switch stored on for a module that is not available yet runs nothing).
 */
export const reindexModules = (modules: readonly ModuleInfo[]) =>
  modules.filter((module) => module.id !== DETECTION && isModuleOn(modules, module.id));

const running = (run: ReindexJob) => run.state === 'queued' || run.state === 'running';

/** Each run once, the first time it is listed: an answer may hold one twice. */
const once = (runs: readonly ReindexJob[]) =>
  runs.filter((run, index) => runs.findIndex((one) => one.id === run.id) === index);

const STATE_TONE: Readonly<Record<ReindexJob['state'], 'accent' | 'neutral'>> = {
  queued: 'neutral',
  running: 'accent',
  done: 'neutral',
  cancelled: 'neutral',
};

function stateText(t: T, state: ReindexJob['state']): string {
  switch (state) {
    case 'queued':
      return t('reindex.state.queued');
    case 'running':
      return t('reindex.state.running');
    case 'done':
      return t('reindex.state.done');
    case 'cancelled':
      return t('reindex.state.cancelled');
  }
}

/** "12 of 40 tracks"; a run not counted yet says nothing more than its state. */
function progressText(t: T, run: ReindexJob): string | null {
  if (run.objectsTotal === 0) return run.state === 'done' ? t('reindex.nothing') : null;
  const done = run.objectsDone + run.footageGone + run.objectsUnchanged + run.objectsFailed;
  return t('reindex.progress', { done: Math.min(done, run.objectsTotal), total: run.objectsTotal });
}

/** The finished runs a page shows (the list needs paging). */
export const RUNS_PAGE = 10;

/**
 * The runs, a page at a time: the first page read now and every few seconds while one is waiting
 * or running, each Load more adding the next page of older finished ones under it. Every run still
 * going is on the first page, so its progress keeps moving; a finished run never changes, so the
 * older ones loaded stay as they are. A read that was asked before a run was changed here (a
 * cancel) is dropped: it would put the old state back. A run seen going and then done or cancelled
 * (here or elsewhere) calls `onDone`: some of its hours were read again.
 */
function useRuns(onDone: () => void) {
  const api = useApi();
  const [runs, setRuns] = useState<ReindexJob[] | null>(null);
  /** The `before` of the next page; undefined once the oldest run is shown. */
  const [next, setNext] = useState<string | undefined>(undefined);
  const [loadingMore, setLoadingMore] = useState(false);
  /** Why the last Load more failed; null when it did not. */
  const [moreError, setMoreError] = useState<unknown>(null);
  /** Whether Load more was pressed: the first page's `next` then no longer says where to go on. */
  const loadedMore = useRef(false);
  const changed = useRef(0);
  /** Runs seen going that ended off the first page, read alone for their new state. */
  const ending = useRef(new Set<string>());
  const seen = useRef<readonly ReindexJob[]>([]);
  const done = useRef(onDone);
  useEffect(() => {
    done.current = onDone;
  });
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  /** A run that ended off the first page, read alone: shown in its place with its new state. */
  const settle = useCallback(
    (id: string) => {
      const put = (run: ReindexJob | null) => {
        ending.current.delete(id);
        if (!mounted.current) return;
        seen.current =
          run === null
            ? seen.current.filter((one) => one.id !== id)
            : seen.current.map((one) => (one.id === id ? run : one));
        setRuns([...seen.current]);
      };
      api.getReindex(id).then(put, () => {
        put(null);
      });
    },
    [api],
  );
  const refresh = useCallback(() => {
    const asked = changed.current;
    api.listReindexPage({ limit: RUNS_PAGE }).then(
      (page) => {
        if (!mounted.current || asked !== changed.current) return;
        const items = once(page.items);
        const ids = new Set(items.map((run) => run.id));
        // Every run still going is on this page: one seen going that is not going here has ended.
        const ended = seen.current.filter(
          (was) =>
            running(was) &&
            !ending.current.has(was.id) &&
            !items.some((run) => run.id === was.id && running(run)),
        );
        // One that ended off this page (older than its finished runs) stays where it was, read
        // alone for its new state.
        const gone = ended.filter((run) => !ids.has(run.id));
        for (const run of gone) ending.current.add(run.id);
        // The finished runs shown that this page no longer holds are older than all of its own.
        const shown = [
          ...items,
          ...seen.current.filter(
            (run) => !ids.has(run.id) && (!running(run) || ending.current.has(run.id)),
          ),
        ];
        seen.current = shown;
        setRuns(shown);
        if (!loadedMore.current) setNext(page.next);
        if (ended.length > 0) done.current();
        for (const run of gone) settle(run.id);
      },
      () => undefined,
    );
  }, [api, settle]);
  const more = () => {
    if (next === undefined) return;
    setLoadingMore(true);
    setMoreError(null);
    api.listReindexPage({ limit: RUNS_PAGE, before: next }).then(
      (page) => {
        if (!mounted.current) return;
        const ids = new Set(seen.current.map((run) => run.id));
        const shown = [
          ...seen.current,
          ...once(page.items).filter((run) => !running(run) && !ids.has(run.id)),
        ];
        seen.current = shown;
        setRuns(shown);
        loadedMore.current = true;
        setNext(page.next);
        setLoadingMore(false);
      },
      (error: unknown) => {
        if (!mounted.current) return;
        setMoreError(error);
        setLoadingMore(false);
      },
    );
  };
  const going = runs?.some(running) === true;
  useEffect(() => {
    refresh();
  }, [refresh]);
  useEffect(() => {
    if (!going) return;
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, TIER2_POLL_MS);
    return () => {
      clearInterval(timer);
    };
  }, [going, refresh]);
  const replace = (run: ReindexJob) => {
    changed.current += 1;
    const ended = !running(run) && seen.current.some((was) => was.id === run.id && running(was));
    seen.current = seen.current.map((one) => (one.id === run.id ? run : one));
    if (ended) done.current();
    setRuns((was) => (was ?? []).map((one) => (one.id === run.id ? run : one)));
  };
  return { runs, refresh, replace, more, hasMore: next !== undefined, loadingMore, moreError };
}

/**
 * Settings › Intelligence, "Re-analyse footage": the hours holding results of an older model, the
 * action that starts a run, and the runs with their progress, state and Cancel. Administrators only.
 */
export function ReindexCard({
  modules,
  names,
  stale,
  phone,
  onRunDone,
}: {
  modules: readonly ModuleInfo[];
  names: ReadonlyMap<string, string>;
  stale: readonly ReindexStale[];
  phone: boolean;
  /** A run finished: the hours of older versions are read again. */
  onRunDone: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const zone = useBoxFormat()?.zone ?? searchZone();
  const { runs, refresh, replace, more, hasMore, loadingMore, moreError } = useRuns(onRunDone);
  const [open, setOpen] = useState(false);
  const [cancelling, setCancelling] = useState<ReadonlySet<string>>(new Set());
  const failures = useSaveFailures();
  const targets = reindexModules(modules);
  const moduleName = (id: string) => modules.find((one) => one.id === id)?.name ?? id;
  const older = stale.filter((one) => one.hours > 0);
  if (targets.length === 0 && (runs === null || runs.length === 0)) return null;

  async function cancel(run: ReindexJob) {
    setCancelling((was) => new Set([...was, run.id]));
    failures.succeed(run.id);
    try {
      replace(await api.cancelReindex(run.id));
    } catch (error) {
      failures.fail(run.id, t('reindex.cancel'), describeError(error).title);
    } finally {
      setCancelling((was) => new Set([...was].filter((id) => id !== run.id)));
    }
  }

  const cameraText = (run: ReindexJob) =>
    run.camera === null ? t('reindex.allCameras') : (names.get(run.camera) ?? run.camera);
  const spanText = (run: ReindexJob) =>
    rangeWords({ from: Date.parse(run.from), to: Date.parse(run.to) }, zone, t);
  const cancelButton = (run: ReindexJob) =>
    running(run) ? (
      <Button
        variant="link"
        busy={cancelling.has(run.id)}
        saveFailure={failures.of(run.id)}
        aria-label={t('reindex.cancelNamed', {
          module: moduleName(run.module),
          camera: cameraText(run),
        })}
        onClick={() => {
          void cancel(run);
        }}
      >
        {t('reindex.cancel')}
      </Button>
    ) : null;
  const state = (run: ReindexJob) => (
    <Badge tone={STATE_TONE[run.state]}>{stateText(t, run.state)}</Badge>
  );

  const columns: TableColumn<ReindexJob>[] = [
    {
      key: 'module',
      header: t('reindex.module'),
      minWidth: 112,
      render: (run) => moduleName(run.module),
    },
    {
      key: 'cameras',
      header: t('reindex.cameras'),
      width: 120,
      wrap: true,
      render: cameraText,
    },
    { key: 'span', header: t('reindex.span'), width: 200, wrap: true, render: spanText },
    {
      key: 'progress',
      header: t('reindex.progressHeader'),
      width: 132,
      render: (run) => progressText(t, run) ?? '',
    },
    { key: 'state', header: t('reindex.stateHeader'), width: 104, render: state },
    {
      key: 'cancel',
      header: t('reindex.cancel'),
      hideHeader: true,
      width: 88,
      render: cancelButton,
    },
  ];

  return (
    <SettingGroup
      title={t('reindex.title')}
      info={t('reindex.info')}
      description={
        older.length === 0
          ? undefined
          : older
              .map((one) =>
                t('reindex.staleLine', { module: moduleName(one.module), count: one.hours }),
              )
              .join(' ')
      }
      action={
        <Button
          variant="secondary"
          disabled={targets.length === 0}
          onClick={() => {
            setOpen(true);
          }}
        >
          {t('reindex.open')}
        </Button>
      }
    >
      {runs !== null &&
        runs.length > 0 &&
        (phone ? (
          <ul className={styles.runs} aria-label={t('reindex.runs')}>
            {runs.map((run) => (
              <li key={run.id} className={styles.run}>
                <span className={styles.runHead}>
                  <span>
                    {t('reindex.runTitle', {
                      module: moduleName(run.module),
                      camera: cameraText(run),
                    })}
                  </span>
                  {state(run)}
                </span>
                <span className={styles.muted}>{spanText(run)}</span>
                {progressText(t, run) !== null && <span>{progressText(t, run)}</span>}
                {cancelButton(run)}
              </li>
            ))}
          </ul>
        ) : (
          <Table label={t('reindex.runs')} columns={columns} rows={runs} rowKey={(run) => run.id} />
        ))}
      {runs !== null && runs.length > 0 && hasMore && (
        <div className={styles.runsMore}>
          {moreError !== null && (
            <LoadFailure quiet error={moreError} onRetry={more}>
              <p role="alert" className={`${screenStyles.message} ${screenStyles.messageError}`}>
                {t('reindex.moreFailed', { reason: describeError(moreError).title })}
              </p>
            </LoadFailure>
          )}
          <Button onClick={more} waiting={loadingMore}>
            {moreError !== null ? t('reindex.moreAgain') : t('reindex.loadMore')}
          </Button>
        </div>
      )}
      {failures.announcer}
      {open && (
        <ReindexDialog
          targets={targets}
          names={names}
          zone={zone}
          onStarted={refresh}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </SettingGroup>
  );
}

/**
 * The dialog's second step: what the run will do, in a sentence and facts (the cameras, the time,
 * about how many hours of footage), that it runs within the budget and replaces older results,
 * then Back and Start, busy until the box answers and marked when it refused.
 */
export function ReindexConfirm({
  module,
  cameras,
  span,
  hours,
  busy,
  failure,
  onBack,
  onStart,
}: {
  module: string;
  cameras: string;
  span: string;
  hours: number;
  busy: boolean;
  failure: SaveFailure | null;
  onBack: () => void;
  onStart: () => void;
}) {
  const { t } = useTranslation('core');
  return (
    <div className={styles.reindexForm}>
      <p>{t('reindex.confirmLead', { module })}</p>
      <KeyValueList
        items={[
          { key: 'cameras', label: t('reindex.cameras'), value: cameras },
          { key: 'time', label: t('reindex.time'), value: span },
          { key: 'footage', label: t('reindex.span'), value: t('reindex.aboutHours', { hours }) },
        ]}
      />
      <p>{t('reindex.confirmBudget')}</p>
      <p>{t('reindex.confirmReplace')}</p>
      <ModalActions>
        <Button block disabled={busy} onClick={onBack}>
          {t('reindex.back')}
        </Button>
        <Button block variant="primary" busy={busy} saveFailure={failure} onClick={onStart}>
          {t('reindex.start')}
        </Button>
      </ModalActions>
    </div>
  );
}

/** Why the box refused a run, at the field it is about, or null when it is about none. */
function fieldOf(error: unknown): { field: 'camera' | 'span'; message: string } | null {
  if (!(error instanceof ApiError)) return null;
  const errors = error.problem.errors ?? [];
  const camera = errors.find((one) => one.path === 'camera');
  if (camera) return { field: 'camera', message: camera.message };
  const span = errors.find((one) => one.path === 'from' || one.path === 'to');
  if (span) return { field: 'span', message: span.message };
  return null;
}

/**
 * The run asked in two steps: what (the module, its cameras, the span), then what it will do and
 * roughly how much footage that is, with Start busy until the box answers. The dialog closes when
 * every run started; a refusal is said at its field, or on Start.
 */
function ReindexDialog({
  targets,
  names,
  zone,
  onStarted,
  onClose,
}: {
  targets: readonly ModuleInfo[];
  names: ReadonlyMap<string, string>;
  zone: string;
  onStarted: () => void;
  onClose: () => void;
}) {
  const { t, i18n } = useTranslation('core');
  const api = useApi();
  const [now] = useState(() => Date.now());
  const [moduleId, setModuleId] = useState(targets[0]?.id ?? '');
  const module = targets.find((one) => one.id === moduleId) ?? targets[0];
  const cameraIds = module?.onCameras ?? [];
  const [ticked, setTicked] = useState<ReadonlySet<string>>(
    () => new Set([ALL_CAMERAS, ...cameraIds]),
  );
  const [range, setRange] = useState<EventRange>('24h');
  const [step, setStep] = useState<'pick' | 'confirm'>('pick');
  const [busy, setBusy] = useState(false);
  const [cameraError, setCameraError] = useState<string | null>(null);
  const [spanError, setSpanError] = useState<string | null>(null);
  const failures = useSaveFailures();

  const picked = cameraIds.filter((id) => ticked.has(id));
  const every = picked.length === cameraIds.length && cameraIds.length > 0;
  const span = rangeOf(range, now, zone);
  const to = Math.min(span.to, now);
  const hours = Math.max(1, Math.round((to - span.from) / HOUR_MS));
  const name = (id: string) => names.get(id) ?? id;
  const title = t('reindex.dialogTitle');

  function pickModule(id: string) {
    setModuleId(id);
    const next = targets.find((one) => one.id === id)?.onCameras ?? [];
    setTicked(new Set([ALL_CAMERAS, ...next]));
    setCameraError(null);
  }

  function review() {
    if (picked.length === 0) {
      setCameraError(t('reindex.pickCamera'));
      return;
    }
    if (!(span.from < to)) {
      setSpanError(t('reindex.pickSpan'));
      return;
    }
    setStep('confirm');
  }

  async function start() {
    if (busy || module === undefined) return;
    setBusy(true);
    failures.succeed('start');
    const base = {
      module: module.id,
      from: new Date(span.from).toISOString(),
      to: new Date(to).toISOString(),
    };
    const requests: StartReindexRequest[] = every
      ? [{ ...base, allCameras: true }]
      : picked.map((camera) => ({ ...base, camera }));
    const started: string[] = [];
    let refusal: { camera: string | null; error: unknown } | null = null;
    for (const request of requests) {
      try {
        await api.startReindex(request);
        started.push(request.camera ?? ALL_CAMERAS);
      } catch (error) {
        refusal = { camera: request.camera ?? null, error };
        break;
      }
    }
    if (started.length > 0) onStarted();
    if (refusal === null) {
      onClose();
      return;
    }
    setBusy(false);
    // The cameras that started are not asked again.
    if (started.length > 0) {
      setTicked(
        (was) => new Set([...was].filter((id) => !started.includes(id) && id !== ALL_CAMERAS)),
      );
    }
    const { error } = refusal;
    const field = fieldOf(error);
    const refused = refusal.camera === null ? t('reindex.allCameras') : name(refusal.camera);
    // Some cameras started before one was refused: said with the refusal, at the cameras, and the
    // ones left are what Start asks for next.
    const partly =
      started.length === 0
        ? ''
        : `${t('reindex.partStarted', {
            cameras: new Intl.ListFormat(i18n.language, { type: 'conjunction' }).format(
              started.map(name),
            ),
          })} `;
    if (error instanceof ApiError && error.problem.type === PROBLEM_MODULE_OFF) {
      setCameraError(partly + t('reindex.moduleOff', { module: module.name, camera: refused }));
      setStep('pick');
    } else if (field?.field === 'camera') {
      setCameraError(partly + field.message);
      setStep('pick');
    } else if (field?.field === 'span') {
      setSpanError(field.message);
      if (partly !== '') setCameraError(partly.trim());
      setStep('pick');
    } else if (partly !== '') {
      setCameraError(
        partly + t('reindex.partRefused', { camera: refused, reason: describeError(error).title }),
      );
      setStep('pick');
    } else {
      failures.fail('start', t('reindex.start'), describeError(error).title);
    }
  }

  const cameraWords = every
    ? t('reindex.everyCamera', { count: picked.length })
    : new Intl.ListFormat(i18n.language, { type: 'conjunction' }).format(picked.map(name));

  return (
    <Modal title={title} onClose={onClose}>
      {step === 'pick' ? (
        <form
          className={styles.reindexForm}
          aria-label={title}
          onSubmit={(event) => {
            event.preventDefault();
            review();
          }}
        >
          {targets.length > 1 && (
            <Select
              label={t('reindex.module')}
              options={targets.map((one) => ({ value: one.id, label: one.name }))}
              value={moduleId}
              onChange={(event) => {
                pickModule(event.target.value);
              }}
            />
          )}
          {/* A dialog's field: its label over it and its refusal under it, never a settings row. */}
          <div className={fieldStyles.field}>
            <span className={fieldStyles.label} aria-hidden="true">
              {t('reindex.cameras')}
            </span>
            <CheckboxTree
              label={t('reindex.cameras')}
              tickParents
              mixedTicksAll
              items={[
                {
                  id: ALL_CAMERAS,
                  label: t('reindex.allCameras'),
                  children: cameraIds.map((id) => ({ id, label: name(id) })),
                },
              ]}
              checked={ticked}
              onChange={(next) => {
                setTicked(next);
                setCameraError(null);
              }}
            />
            {cameraError !== null && (
              <span className={fieldStyles.error} role="alert">
                {cameraError}
              </span>
            )}
          </div>
          <div>
            <TimeMenu
              zone={zone}
              now={now}
              range={range}
              anyTime={false}
              hoursEachDay={false}
              onChange={(choice) => {
                setRange(choice.range);
                setSpanError(null);
              }}
            />
            {spanError !== null && (
              <span className={fieldStyles.error} role="alert">
                {spanError}
              </span>
            )}
          </div>
          <ModalActions>
            <Button block onClick={onClose}>
              {t('reindex.close')}
            </Button>
            <Button block variant="primary" type="submit">
              {t('reindex.next')}
            </Button>
          </ModalActions>
        </form>
      ) : (
        <>
          <ReindexConfirm
            module={module?.name ?? ''}
            cameras={cameraWords}
            span={rangeWords({ from: span.from, to }, zone, t)}
            hours={hours * picked.length}
            busy={busy}
            failure={failures.of('start')}
            onBack={() => {
              failures.succeed('start');
              setStep('pick');
            }}
            onStart={() => {
              void start();
            }}
          />
          {failures.announcer}
        </>
      )}
    </Modal>
  );
}
