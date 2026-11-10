import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { ModuleInfo, ReindexStale, Tier2Backlog, Tier2BacklogRow } from '../../api/types';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { Table, type TableColumn } from '../../components/Table';
import { BudgetMeter } from '../../components/UsageBar';
import { formatClock } from '../../time/boxTime';
import { useTwelveHour } from '../search/TimeMenu';
import { clockText } from '../search/timeRange';
import { ClockSetting, DurationSetting } from './fields';
import { spanWords } from './spanWords';
import styles from './intelligence.module.css';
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
  Object.values(row.held ?? {}).reduce((sum, count) => sum + (count ?? 0), 0);

/** Reads the budget and the backlog, and the hours of older model versions, while the page shows. */
export function useTier2(enabled: boolean): {
  backlog: Tier2Backlog | null;
  stale: readonly ReindexStale[];
} {
  const api = useApi();
  const [backlog, setBacklog] = useState<Tier2Backlog | null>(null);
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
        if (mounted.current) {
          setBacklog((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
        }
      },
      () => undefined,
    );
    api.getReindexStale().then(
      (next) => {
        if (mounted.current) {
          setStale((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
        }
      },
      () => undefined,
    );
  }, [api]);
  useEffect(() => {
    if (!enabled) return;
    refresh();
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, TIER2_POLL_MS);
    return () => {
      clearInterval(timer);
    };
  }, [enabled, refresh]);
  return { backlog: enabled ? backlog : null, stale: enabled ? stale : [] };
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
 * The analysis budget (1f D6): the rolling hour's use against the box's cap, with the jobs it holds
 * and when they run again; tonight's window against its budget; and the four settings. Inside the
 * page's form: its Save bar saves them.
 */
export function BudgetCard({
  scope,
  backlog,
}: {
  scope: SettingsScope;
  backlog: Tier2Backlog | null;
}) {
  const { t } = useTranslation('core');
  const twelve = useTwelveHour();
  const format = (seconds: number) => spanWords(t, seconds);
  const words = {
    used: t('tier2.budget.used'),
    left: t('tier2.budget.left'),
    over: t('tier2.budget.over'),
    cap: t('tier2.budget.cap'),
  };
  const heldNow = backlog?.rows.reduce((sum, row) => sum + held(row), 0) ?? 0;
  const resumes = backlog?.hour.resumesAt ?? null;
  const heldNote =
    heldNow === 0
      ? undefined
      : resumes === null
        ? t('tier2.budget.held', { count: heldNow })
        : t('tier2.budget.heldUntil', { count: heldNow, at: formatClock(resumes) });
  return (
    <SettingGroup title={t('tier2.budget.title')} info={t('tier2.budget.info')}>
      {backlog !== null && (
        <div className={styles.meters}>
          <BudgetMeter
            title={t('tier2.budget.hour')}
            label={t('tier2.budget.hourMeter')}
            note={heldNote}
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
      <DurationSetting
        scope={scope}
        layer="global"
        path="analysis.tier2_hourly_seconds"
        label={t('tier2.budget.hourly')}
        min={0}
        max={HOURLY_MAX_SECONDS}
      />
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

/**
 * The backlog per camera and module: the jobs waiting and those the budget holds, the oldest one's
 * age, the jobs dropped because their footage went first, and the camera's hour against its own
 * cap (the box's when it has none). On a phone a card each.
 */
export function BacklogCard({
  backlog,
  names,
  modules,
  phone,
}: {
  backlog: Tier2Backlog | null;
  names: ReadonlyMap<string, string>;
  modules: readonly ModuleInfo[];
  phone: boolean;
}) {
  const { t } = useTranslation('core');
  const [now] = useState(() => Date.now());
  if (backlog === null) return null;
  const lines: BacklogLine[] = backlog.rows.map((row) => ({
    row,
    camera: names.get(row.camera) ?? row.camera,
    module: modules.find((one) => one.id === row.module)?.name ?? row.module,
  }));
  const age = (row: Tier2BacklogRow) =>
    row.oldestAt === null ? null : spanWords(t, (now - Date.parse(row.oldestAt)) / 1000);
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
        <SettingNote>{t('tier2.backlog.empty')}</SettingNote>
      </SettingGroup>
    );
  }
  if (phone) {
    return (
      <SettingGroup title={t('tier2.backlog.title')} variant="plain">
        <div className={styles.cards}>
          {lines.map((line) => (
            <SettingGroup
              key={`${line.row.camera}-${line.row.module}`}
              title={t('tier2.backlog.cardTitle', { camera: line.camera, module: line.module })}
            >
              <KeyValueList
                items={[
                  {
                    key: 'waiting',
                    label: t('tier2.backlog.waiting'),
                    value: String(waiting(line.row)),
                  },
                  { key: 'held', label: t('tier2.backlog.held'), value: String(held(line.row)) },
                  { key: 'oldest', label: t('tier2.backlog.oldest'), value: age(line.row) ?? none },
                  {
                    key: 'skipped',
                    label: t('tier2.backlog.skipped'),
                    value: String(line.row.skippedFootageGone),
                  },
                  { key: 'hour', label: t('tier2.backlog.hour'), value: hour(line.row) },
                ]}
              />
            </SettingGroup>
          ))}
        </div>
      </SettingGroup>
    );
  }
  const columns: TableColumn<BacklogLine>[] = [
    {
      key: 'camera',
      header: t('tier2.backlog.camera'),
      minWidth: 96,
      render: (line) => line.camera,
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
      render: (line) => <Figure text={age(line.row)} missing={none} />,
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
      <Table
        label={t('tier2.backlog.title')}
        columns={columns}
        rows={lines}
        rowKey={(line) => `${line.row.camera}-${line.row.module}`}
      />
    </SettingGroup>
  );
}
