import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { ModuleInfo, ReindexStale, Tier2Backlog, Tier2BacklogRow } from '../../api/types';
import { Collapsible } from '../../components/Collapsible';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { Table, type TableColumn } from '../../components/Table';
import { cameraHref } from './CamerasSection';
import { spanWords } from './spanWords';
import styles from './intelligence.module.css';
import settingStyles from './settings.module.css';

/*
 * Settings › Intelligence › Background analysis (1f Task 19): the backlog per camera and module with
 * its oldest job, the jobs dropped for gone footage, and the hour's analysis of each. There is no
 * budget to set: the owner removed the hourly cap and the night's budget on 2026-11-30, and older
 * footage is analysed whenever the live cameras leave room. Each module's own state, worker and
 * figures are in its panel on Settings › Modules.
 */

/** How often the backlog is read while the page shows. */
export const TIER2_POLL_MS = 5000;

/** Jobs waiting in a backlog row, of every class. */
const waiting = (row: Tier2BacklogRow) =>
  Object.values(row.queued).reduce((sum, count) => sum + count, 0);

/**
 * Reads the backlog every few seconds while the page shows, with the time of each
 * read (an age moves on with it). The hours of older model versions are a costly count on the box:
 * read once, and again on `reloadStale` (a re-analysis that finished).
 */
export function useTier2(enabled: boolean): {
  backlog: Tier2Backlog | null;
  readAt: number;
  stale: readonly ReindexStale[];
  reloadStale: () => void;
} {
  const api = useApi();
  const [backlog, setBacklog] = useState<Tier2Backlog | null>(null);
  const [readAt, setReadAt] = useState(() => Date.now());
  const [stale, setStale] = useState<readonly ReindexStale[]>([]);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  const refresh = useCallback(() => {
    // A read that fails keeps what was drawn; the next one tries again.
    api.getTier2Backlog().then(
      (next) => {
        if (!mounted.current) return;
        setBacklog((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
        setReadAt(Date.now());
      },
      () => undefined,
    );
  }, [api]);
  const reloadStale = useCallback(() => {
    api.getReindexStale().then(
      (next) => {
        if (mounted.current) setStale(next);
      },
      () => undefined,
    );
  }, [api]);
  useEffect(() => {
    if (!enabled) return;
    refresh();
    reloadStale();
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, TIER2_POLL_MS);
    return () => {
      clearInterval(timer);
    };
  }, [enabled, refresh, reloadStale]);
  return {
    backlog: enabled ? backlog : null,
    readAt,
    stale: enabled ? stale : [],
    reloadStale,
  };
}

/** A figure, or a dash read out as what it lacks. */
function Figure({ text, missing }: { text: string | null; missing: string }) {
  return text === null ? (
    <>
      <span aria-hidden="true">–</span>
      <span className="sr-only">{missing}</span>
    </>
  ) : (
    <>{text}</>
  );
}

// ---------- The backlog ----------

interface BacklogLine {
  row: Tier2BacklogRow;
  camera: string;
  module: string;
}

/** A module's backlog summed over its cameras, for the phone's summary. */
interface ModuleBacklog {
  id: string;
  name: string;
  lines: BacklogLine[];
}

/**
 * The second look at moments the detector was too busy for, in plain words: how much waits for it, and what
 * it came to. Nothing while it has nothing to say.
 */
function RecheckNote({ backlog }: { backlog: Tier2Backlog }) {
  const { t } = useTranslation('core');
  const recheck = backlog.recheck;
  if (recheck === undefined || recheck === null) return null;
  return (
    <SettingNote>
      {recheck.waiting > 0
        ? t('tier2.recheck.waiting', {
            count: recheck.waiting,
            length: spanWords(t, recheck.waitingSeconds),
          })
        : t('tier2.recheck.none')}
      {recheck.found > 0 && ` ${t('tier2.recheck.found', { count: recheck.found })}`}
      {recheck.footageGone > 0 && ` ${t('tier2.recheck.gone', { count: recheck.footageGone })}`}
      {recheck.tooMany > 0 && ` ${t('tier2.recheck.tooMany', { count: recheck.tooMany })}`}
      {recheck.failed > 0 && ` ${t('tier2.recheck.failed', { count: recheck.failed })}`}
    </SettingNote>
  );
}

/**
 * What each module's catch-up has left, in plain words: older footage is described by itself, whenever
 * the box has compute to spare, so this says how far it is and what can no longer be done.
 */
function CatchUpNotes({
  backlog,
  modules,
}: {
  backlog: Tier2Backlog;
  modules: readonly ModuleInfo[];
}) {
  const { t } = useTranslation('core');
  return (backlog.catchUp ?? []).map((one) => {
    const module = modules.find((each) => each.id === one.module)?.name ?? one.module;
    const tracks = t('tier2.catchUp.tracks', { count: one.objects });
    const hours = t('tier2.catchUp.hours', { count: one.hours });
    return (
      <SettingNote key={one.module}>
        {one.objects > 0 && one.hours > 0
          ? t('tier2.catchUp.leftBoth', { module, tracks, hours })
          : one.objects + one.hours > 0
            ? t('tier2.catchUp.leftOne', { module, what: one.objects > 0 ? tracks : hours })
            : t('tier2.catchUp.done', { module })}
        {one.noFootage > 0 && ` ${t('tier2.catchUp.noFootage', { count: one.noFootage })}`}
        {one.failed > 0 && ` ${t('tier2.catchUp.failed', { count: one.failed })}`}
      </SettingNote>
    );
  });
}

/**
 * The backlog per camera and module: the jobs waiting, the oldest one's age (as of the last read),
 * the jobs dropped because their footage went first, and the camera's analysis in the last hour.
 * On a phone a summary per module, its cameras in a collapsible list under it.
 */
export function BacklogCard({
  backlog,
  readAt,
  names,
  modules,
  phone,
}: {
  backlog: Tier2Backlog | null;
  readAt: number;
  names: ReadonlyMap<string, string>;
  modules: readonly ModuleInfo[];
  phone: boolean;
}) {
  const { t } = useTranslation('core');
  if (backlog === null) return null;
  const lines: BacklogLine[] = backlog.rows.map((row) => ({
    row,
    camera: names.get(row.camera) ?? row.camera,
    module: modules.find((one) => one.id === row.module)?.name ?? row.module,
  }));
  const ageOf = (oldestAt: string | null) =>
    oldestAt === null ? null : spanWords(t, (readAt - Date.parse(oldestAt)) / 1000);
  const hour = (row: Tier2BacklogRow) => spanWords(t, row.usedSeconds);
  const none = t('tier2.backlog.none');
  if (lines.length === 0) {
    return (
      <SettingGroup title={t('tier2.backlog.title')}>
        <CatchUpNotes backlog={backlog} modules={modules} />
        <RecheckNote backlog={backlog} />
        <SettingNote>{t('tier2.backlog.empty')}</SettingNote>
      </SettingGroup>
    );
  }
  if (phone) {
    const byModule: ModuleBacklog[] = [];
    for (const line of lines) {
      const group = byModule.find((one) => one.id === line.row.module);
      if (group) group.lines.push(line);
      else byModule.push({ id: line.row.module, name: line.module, lines: [line] });
    }
    const sum = (group: ModuleBacklog, of: (row: Tier2BacklogRow) => number) =>
      group.lines.reduce((total, line) => total + of(line.row), 0);
    const oldest = (group: ModuleBacklog) =>
      group.lines
        .map((line) => line.row.oldestAt)
        .filter((at) => at !== null)
        .sort()[0] ?? null;
    return (
      <SettingGroup title={t('tier2.backlog.title')} info={t('tier2.backlog.info')}>
        <CatchUpNotes backlog={backlog} modules={modules} />
        <RecheckNote backlog={backlog} />
        {byModule.map((group) => (
          <div key={group.id} className={styles.backlogModule}>
            <h3 className={styles.backlogModuleName}>{group.name}</h3>
            <KeyValueList
              items={[
                {
                  key: 'waiting',
                  label: t('tier2.backlog.waiting'),
                  value: String(sum(group, waiting)),
                },
                {
                  key: 'oldest',
                  label: t('tier2.backlog.oldest'),
                  value: ageOf(oldest(group)) ?? none,
                },
                {
                  key: 'skipped',
                  label: t('tier2.backlog.skipped'),
                  value: String(sum(group, (row) => row.skippedFootageGone)),
                },
                {
                  key: 'hour',
                  label: t('tier2.backlog.hour'),
                  value: spanWords(
                    t,
                    sum(group, (row) => row.usedSeconds),
                  ),
                },
              ]}
            />
            <Collapsible
              variant="link"
              title={t('tier2.backlog.camerasOf', { count: group.lines.length })}
            >
              <ul
                className={styles.runs}
                aria-label={t('tier2.backlog.camerasOf', { count: group.lines.length })}
              >
                {group.lines.map((line) => (
                  <li key={line.row.camera} className={styles.run}>
                    <a
                      className={settingStyles.link}
                      href={cameraHref(line.row.camera, 'settings')}
                    >
                      {line.camera}
                    </a>
                    <span className={styles.muted}>
                      {t('tier2.backlog.cameraLine', {
                        waiting: waiting(line.row),
                        oldest: ageOf(line.row.oldestAt) ?? none,
                        hour: hour(line.row),
                      })}
                    </span>
                  </li>
                ))}
              </ul>
            </Collapsible>
          </div>
        ))}
      </SettingGroup>
    );
  }
  const columns: TableColumn<BacklogLine>[] = [
    {
      key: 'camera',
      header: t('tier2.backlog.camera'),
      minWidth: 96,
      // Its name leads to its panel.
      render: (line) => (
        <a className={settingStyles.link} href={cameraHref(line.row.camera, 'settings')}>
          {line.camera}
        </a>
      ),
    },
    { key: 'module', header: t('tier2.backlog.module'), width: 140, render: (line) => line.module },
    {
      key: 'waiting',
      header: t('tier2.backlog.waiting'),
      width: 84,
      render: (line) => String(waiting(line.row)),
    },
    {
      key: 'oldest',
      header: t('tier2.backlog.oldest'),
      width: 96,
      render: (line) => <Figure text={ageOf(line.row.oldestAt)} missing={none} />,
    },
    {
      key: 'skipped',
      header: t('tier2.backlog.skipped'),
      info: t('tier2.backlog.skippedInfo'),
      width: 96,
      render: (line) => String(line.row.skippedFootageGone),
    },
    {
      key: 'hour',
      header: t('tier2.backlog.hour'),
      info: t('tier2.backlog.hourInfo'),
      width: 140,
      wrap: true,
      render: (line) => hour(line.row),
    },
  ];
  return (
    <SettingGroup title={t('tier2.backlog.title')} info={t('tier2.backlog.info')}>
      <CatchUpNotes backlog={backlog} modules={modules} />
      <RecheckNote backlog={backlog} />
      <Table
        label={t('tier2.backlog.title')}
        columns={columns}
        rows={lines}
        rowKey={(line) => `${line.row.camera}-${line.row.module}`}
      />
    </SettingGroup>
  );
}
