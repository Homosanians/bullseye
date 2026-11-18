import type { TFunction } from 'i18next';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { ModuleInfo, ReindexStale, Tier2Backlog, Tier2BacklogRow } from '../../api/types';
import { Collapsible } from '../../components/Collapsible';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { Table, type TableColumn } from '../../components/Table';
import { BudgetMeter } from '../../components/UsageBar';
import { formatClock, formatDateWords, useBoxFormat, useTwelveHour } from '../../time/boxTime';
import { searchZone } from '../search/searchZone';
import { clockText } from '../search/timeRange';
import { ZoneClock } from '../zoneClock';
import { cameraHref } from './CamerasSection';
import { ClockSetting, DurationSetting, type Layer } from './fields';
import { spanWords } from './spanWords';
import styles from './intelligence.module.css';
import settingStyles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * Settings › Intelligence, the tier-2 part (1f Task 19): the rolling hour's analysis against the
 * box's cap and tonight's budget, with the budget's settings (1f D6); and the backlog per camera and
 * module with its oldest job, the jobs dropped for gone footage, and each camera's own cap. Each
 * module's own state, worker and figures are in its panel on Settings › Modules.
 */

/** How often the budget and the backlog are read while the page shows. */
export const TIER2_POLL_MS = 5000;

/** The budget's bounds, as `SettingsValidator` takes them (`SettingLimits`). */
const HOURLY_MAX_SECONDS = 3600;
const NIGHT_MAX_SECONDS = 86_400;

/** Jobs waiting in a backlog row, of every class. */
const waiting = (row: Tier2BacklogRow) =>
  Object.values(row.queued).reduce((sum, count) => sum + count, 0);

/** Jobs the budget holds now in a backlog row, of every class. */
const held = (row: Tier2BacklogRow) =>
  Object.values(row.held ?? {}).reduce((sum, count) => sum + count, 0);

/**
 * Reads the budget and the backlog every few seconds while the page shows, with the time of each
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

// ---------- The budget ----------

/**
 * The hourly budget (`analysis.tier2_hourly_seconds`, 1f D6): on the global layer the box's total,
 * on a camera's that camera's own share. One row for both, as every setting of both levels.
 */
export function HourlyBudgetSetting({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { t } = useTranslation('core');
  return (
    <DurationSetting
      scope={scope}
      layer={layer}
      path="analysis.tier2_hourly_seconds"
      label={t('tier2.budget.hourly')}
      min={0}
      max={HOURLY_MAX_SECONDS}
    />
  );
}

/**
 * When held work resumes, in the box's zone: "at 14:40" today, "tomorrow at 01:00", else with its
 * date ("on 12 Nov at 01:00").
 */
export function resumeWords(t: TFunction, at: string, now: number, zone: string): string {
  const ms = Date.parse(at);
  const clock = new ZoneClock(zone);
  const time = formatClock(ms, { timeZone: zone });
  const day = clock.dateValue(ms);
  if (day === clock.dateValue(now)) return t('tier2.budget.resumesToday', { time });
  const today = clock.dayOfDateValue(clock.dateValue(now));
  if (today !== null && day === clock.dateValue(today.toMs)) {
    return t('tier2.budget.resumesTomorrow', { time });
  }
  return t('tier2.budget.resumesOn', {
    date: formatDateWords(ms, { timeZone: zone, year: false }),
    time,
  });
}

/**
 * The analysis budget (1f D6): the rolling hour's use against the box's cap, with the jobs it holds
 * and when they run again; tonight's window against its budget; and the four settings. Inside the
 * page's form: its Save bar saves them. Jobs held by a camera's own budget are said apart, with no
 * time: the box's "resumes" is of its own cap.
 */
export function BudgetCard({
  scope,
  backlog,
  readAt,
}: {
  scope: SettingsScope;
  backlog: Tier2Backlog | null;
  /** When the backlog was read: what "today" is for the time work resumes. */
  readAt: number;
}) {
  const { t } = useTranslation('core');
  const twelve = useTwelveHour();
  const zone = useBoxFormat()?.zone ?? searchZone();
  const format = (seconds: number) => spanWords(t, seconds);
  const words = {
    used: t('tier2.budget.used'),
    left: t('tier2.budget.left'),
    over: t('tier2.budget.over'),
    cap: t('tier2.budget.cap'),
  };
  const rows = backlog?.rows ?? [];
  const boxHeld = rows
    .filter((row) => row.capSeconds === null)
    .reduce((sum, row) => sum + held(row), 0);
  const cameraHeld = rows
    .filter((row) => row.capSeconds !== null)
    .reduce((sum, row) => sum + held(row), 0);
  const resumes = backlog?.hour.resumesAt ?? null;
  const notes = [
    boxHeld === 0
      ? null
      : resumes === null
        ? t('tier2.budget.held', { count: boxHeld })
        : t('tier2.budget.heldUntil', {
            count: boxHeld,
            when: resumeWords(t, resumes, readAt, zone),
          }),
    cameraHeld === 0 ? null : t('tier2.budget.heldByCamera', { count: cameraHeld }),
  ].filter((note) => note !== null);
  return (
    <SettingGroup title={t('tier2.budget.title')} info={t('tier2.budget.info')}>
      {backlog !== null && (
        <div className={styles.meters}>
          <BudgetMeter
            title={t('tier2.budget.hour')}
            label={t('tier2.budget.hourMeter')}
            note={notes.length === 0 ? undefined : notes.join(' ')}
            used={backlog.hour.usedSeconds}
            cap={backlog.hour.capSeconds}
            format={format}
            words={words}
          />
          <BudgetMeter
            title={t('tier2.budget.tonight', {
              from: clockText(backlog.tonight.from, twelve),
              to: clockText(backlog.tonight.to, twelve),
            })}
            label={t('tier2.budget.tonightMeter')}
            used={backlog.tonight.usedSeconds}
            cap={backlog.tonight.budgetSeconds}
            format={format}
            words={words}
          />
        </div>
      )}
      <HourlyBudgetSetting scope={scope} layer="global" />
      <ClockSetting
        scope={scope}
        layer="global"
        path="analysis.overnight_from"
        label={t('tier2.budget.nightFrom')}
      />
      <ClockSetting
        scope={scope}
        layer="global"
        path="analysis.overnight_to"
        label={t('tier2.budget.nightTo')}
      />
      <DurationSetting
        scope={scope}
        layer="global"
        path="analysis.overnight_seconds"
        label={t('tier2.budget.night')}
        min={0}
        max={NIGHT_MAX_SECONDS}
      />
    </SettingGroup>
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
 * The backlog per camera and module: the jobs waiting and those the budget holds, the oldest one's
 * age (as of the last read), the jobs dropped because their footage went first, and the camera's
 * hour against its own cap (the box's when it has none; the camera's own is set in its panel, where
 * its name leads). On a phone a summary per module, its cameras in a collapsible list under it.
 */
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
  const hour = (row: Tier2BacklogRow) =>
    row.capSeconds === null
      ? spanWords(t, row.usedSeconds)
      : t('tier2.backlog.usedOfCap', {
          used: spanWords(t, row.usedSeconds),
          cap: spanWords(t, row.capSeconds),
        });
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
                { key: 'held', label: t('tier2.backlog.held'), value: String(sum(group, held)) },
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
                        held: held(line.row),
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
      // Its name leads to its panel, where its own hourly budget is set.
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
      key: 'held',
      header: t('tier2.backlog.held'),
      info: t('tier2.backlog.heldInfo'),
      width: 80,
      render: (line) => String(held(line.row)),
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
