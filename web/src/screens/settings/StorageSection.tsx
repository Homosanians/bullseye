import { Info } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useState } from 'react';
import type { Health, RetentionStrategy } from '../../api/types';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Collapsible } from '../../components/Collapsible';
import { InfoTip } from '../../components/InfoTip';
import { NumberField } from '../../components/NumberField';
import { areaHref } from '../areas';
import { RadioGroup } from '../../components/Radio';
import { SegmentedControl } from '../../components/SegmentedControl';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { TabPanel } from '../../components/Tabs';
import { AutomaticRetentionRows, CameraSharingRow } from './RetentionAutomatic';
import { StorageOverview } from './StorageOverview';
import { eventLogDays } from './EventLogCap';
import { StoragePerCamera } from './StoragePerCamera';
import { formatBytes as formatSize } from '../dashboardFacts';
import { footageOlderThan } from './retentionPreview';
import { STRATEGY_INFO } from './retentionText';
import { settingDefault } from '../../api/settingDefaults';
import { caption, ChoiceSetting, current, NumberSetting, RevealedNumber } from './fields';
import { SectionForm } from './SectionForm';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';
import { formatBytes } from './storageSize';
import {
  daysOf,
  refused,
  asked,
  days,
  FixedDaysRows,
  type AdvancedProps,
  type SectionProps,
} from './sections';

/*
 * Settings › Storage & Retention: the global cards. Apart from `sections`, whose rows a camera's panel
 * draws too: the panel never draws these, and must not load them.
 */

/**
 * The space cases hold, under the bar: all the footage they lock, and the part
 * only they keep, which regular and event retention would already have deleted. Nothing with no
 * case; the total alone while the recorder does not know the part yet.
 */
function CasesSpace({ storage }: { storage: NonNullable<Health['storage']> }) {
  const locked = storage.lockedBytes;
  if (typeof locked !== 'number' || locked <= 0) return null;
  const only = storage.casesOnlyBytes;
  return (
    <p className={`${styles.withInfo} ${styles.casesSpace}`}>
      <span>
        Cases hold {formatSize(locked)}
        {typeof only === 'number' ? `; ${formatSize(only)} of it only cases keep.` : '.'}
      </span>
      <InfoTip about="the space cases hold">
        Footage in a case is never deleted. The first figure is all of it. The second is the footage
        that regular and event retention would already have deleted: the space the cases really
        cost.
      </InfoTip>
    </p>
  );
}

function StorageFigures({ health }: { health: Health | null }) {
  const storage = health?.storage ?? null;
  if (!storage) {
    return (
      <div className={styles.storageHead}>
        <p className={`${styles.headline} ${styles.headlineMuted}`}>
          The storage figures cannot be read right now.
        </p>
      </div>
    );
  }
  const filesystem = storage.filesystemBytes;
  // "Fewer days than asked for" is true of the fixed days only: the automatic retention asks for none.
  const short =
    storage.strategy === 'days' &&
    storage.reachDays !== null &&
    storage.reachDays < storage.totalDays;
  // The effective limit is what the disk can hold, less than the configured one: said beside it.
  // The media core's own alert says how much less, share of the disk or size alike; it is shown
  // here as a warning, in its words, which carry the figures.
  const capped = storage.limitedByFreeSpace;
  const unreachable = health?.alerts.find((alert) => alert.kind === 'retention-limit-unreachable');
  return (
    <div className={styles.storageHead}>
      <p className={`${styles.headline} ${short ? styles.headlineWarning : styles.headlineOk}`}>
        {short ? 'The space limit holds fewer days than asked for' : 'Storage is within its limit'}
      </p>
      <StorageOverview
        storage={storage}
        format={formatBytes}
        detailed
        marker={{
          value: storage.limitBytes,
          label: capped ? 'Space limit (limited by free space)' : 'Space limit',
        }}
      />
      <div className={styles.facts}>
        <p>
          {formatBytes(storage.usedBytes)} of {formatBytes(storage.limitBytes)} used (the space
          limit{capped ? ', limited by free space' : ''})
          {filesystem === null
            ? '. The size of the disk could not be read; the limit is used as set.'
            : `; the disk can hold ${formatBytes(filesystem)} of recordings.`}
        </p>
        {unreachable && (
          <p className={styles.warning}>
            {unreachable.message} Make room on the disk, or set a smaller limit.
          </p>
        )}
        {storage.reachDays !== null && (
          <p>The space limit holds about {daysOf(Math.round(storage.reachDays))} of footage.</p>
        )}
        {storage.audioSpaceFreed === false && <p>Expired audio frees no space on this disk.</p>}
        {short && (
          <p className={styles.warning}>
            That is fewer than the {daysOf(storage.totalDays)} asked for: when space runs out, the
            oldest footage is removed first.
          </p>
        )}
      </div>
    </div>
  );
}

/**
 * The most a fixed size may be, in the words the server's refusal uses (`SettingsApi.OverTheDisk`):
 * what the disk holds, rounded down to a whole GB (a whole MB under one), so the figure said is
 * taken. Null when the size fits (`bytes > holds` is over, as the media core caps) or when the
 * disk's figure is not known (the size is then used as set).
 */
export function overTheDisk(bytes: unknown, holds: number | null | undefined): string | null {
  if (typeof bytes !== 'number' || typeof holds !== 'number' || bytes <= holds) return null;
  const most = Math.max(0, holds);
  const said =
    most >= 1e9 ? `${String(Math.floor(most / 1e9))} GB` : `${String(Math.floor(most / 1e6))} MB`;
  return `This disk holds at most ${said} of recordings.`;
}

const SPACE_PERCENT = 'storage.space_limit_percent';
const SPACE_BYTES = 'storage.space_limit_bytes';

/**
 * The space limit: a share of the disk, a fixed size (which replaces the share when set), or all
 * the space, which is the share at 100 % with no size (finding 2: what the disk holds).
 */
function SpaceLimit({ scope, health }: { scope: SettingsScope; health: Health | null }) {
  const { t } = useTranslation('core');
  const percent = scope.stored(SPACE_PERCENT);
  const bytes = scope.stored(SPACE_BYTES);
  if (!percent) return null;
  // An edit decides the mode (an emptied size field stays a size field); else what is stored.
  const bytesEdit = scope.draft[SPACE_BYTES];
  const fixed =
    bytes !== undefined && (bytesEdit ? bytesEdit.inherit !== true : bytes.value !== null);
  const bytesPath = SPACE_BYTES;
  const percentEdit = scope.draft[SPACE_PERCENT];
  // 100 % is "All the space" when stored or picked; typed into the share field it stays a share,
  // so the field does not vanish under the typing.
  const all =
    !fixed &&
    (percentEdit
      ? percentEdit.text === undefined && percentEdit.wire === 100
      : percent.value === 100);
  const sizeText =
    (bytesEdit?.inherit ? undefined : bytesEdit?.text) ??
    (typeof bytes?.value === 'number' ? String(Math.round(bytes.value / 1e9)) : '');
  const percentText =
    scope.draft[SPACE_PERCENT]?.text ??
    (typeof percent.value === 'number' ? String(percent.value) : '');
  const sizeValue = bytesEdit ? (bytesEdit.inherit ? null : bytesEdit.wire) : bytes?.value;
  const over = fixed ? overTheDisk(sizeValue, health?.storage?.filesystemBytes) : null;
  const takeAll = () => {
    scope.setDraft(bytesPath, { wire: null, complete: true, inherit: true });
    if (percent.value === 100) scope.discard([SPACE_PERCENT]);
    else scope.setDraft(SPACE_PERCENT, { wire: 100, complete: true });
  };
  const share = () => {
    scope.setDraft(bytesPath, { wire: null, complete: true, inherit: true });
    if (percent.value !== 100) {
      scope.discard([SPACE_PERCENT]);
      return;
    }
    const start = settingDefault(SPACE_PERCENT);
    const value = typeof start === 'number' && start < 100 ? start : 90;
    scope.setDraft(SPACE_PERCENT, { text: String(value), wire: value, complete: true });
  };
  return (
    <SettingRow
      label="Space limit"
      labelFor="group"
      kind="choice"
      summary={
        all
          ? t('settingRow.allTheSpace')
          : fixed
            ? t('settingRow.gigabytes', { size: sizeText })
            : `${percentText} %`
      }
      info="Recordings never use more than this. The real limit is the smaller of this and what the disk has; when it fills, the oldest footage goes first. All the space is what the disk holds beside its other data and the space kept free."
      path={fixed ? bytesPath : SPACE_PERCENT}
      error={scope.errors[fixed ? bytesPath : SPACE_PERCENT] ?? over ?? undefined}
      {...(fixed
        ? caption(scope, 'global', bytesPath, 'Space limit size', (value) =>
            typeof value === 'number' ? formatBytes(value) : 'a share of the disk',
          )
        : caption(scope, 'global', SPACE_PERCENT, 'Space limit'))}
    >
      {(ids) => (
        <div className={styles.inline}>
          {bytes && (
            <SegmentedControl
              label="Space limit as"
              options={[
                { value: 'share', label: 'Share' },
                { value: 'size', label: 'Fixed size' },
                { value: 'all', label: 'All the space' },
              ]}
              value={fixed ? 'size' : all ? 'all' : 'share'}
              describedBy={ids.describedBy}
              onChange={(next) => {
                if (next === 'share') {
                  share();
                } else if (next === 'all') {
                  takeAll();
                } else {
                  const limit = health?.storage?.limitBytes ?? 1e12;
                  const gb = Math.max(1, Math.floor(limit / 1e9));
                  scope.setDraft(bytesPath, { text: String(gb), wire: gb * 1e9, complete: true });
                  scope.discard([SPACE_PERCENT]);
                }
              }}
            />
          )}
          {all ? null : fixed ? (
            <NumberField
              label="Space limit size"
              hideLabel
              unit="GB"
              min={1}
              value={sizeText}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(text) => {
                const value =
                  text.trim() !== '' && Number(text) > 0 ? Math.round(Number(text) * 1e9) : null;
                scope.setDraft(bytesPath, { text, wire: value, complete: value !== null });
              }}
            />
          ) : (
            <NumberField
              label="Space limit (% of the disk)"
              hideLabel
              unit="%"
              min={1}
              max={100}
              step="any"
              value={percentText}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(text) => {
                const value =
                  text.trim() !== '' && Number.isFinite(Number(text)) ? Number(text) : null;
                scope.setDraft('storage.space_limit_percent', {
                  text,
                  wire: value,
                  complete: value !== null,
                });
              }}
            />
          )}
          {over && (
            <Button type="button" variant="secondary" onClick={takeAll}>
              Use all the space
            </Button>
          )}
        </div>
      )}
    </SettingRow>
  );
}

const MIB = 1024 * 1024;
/** The smallest budget the server takes when one is set (`SettingLimits`): the start of "Fixed". */
const MIN_WRITE_QUEUE_MIB = 64;

function WriteQueueBudget({ scope }: { scope: SettingsScope }) {
  const { t } = useTranslation('core');
  const path = 'storage.write_queue_budget_bytes';
  const stored = scope.stored(path);
  if (!stored) return null;
  const value = current(scope, path);
  const edit = scope.draft[path];
  const fixed = edit ? edit.inherit !== true : value !== null;
  return (
    <>
      <SettingRow
        label="Write queue memory"
        labelFor="group"
        info="Memory shared by the queues that hold footage while the disk catches up. Automatic is 1/16 of the memory, at least 64 MiB."
        kind="choice"
        summary={fixed ? t('settingRow.fixed') : t('settingRow.automatic')}
        path={path}
        error={fixed ? undefined : scope.errors[path]}
        {...caption(scope, 'global', path, 'Write queue memory', (bytes) =>
          typeof bytes === 'number' ? `${bytes / MIB} MiB` : 'automatic',
        )}
      >
        {(ids) => (
          <RadioGroup
            label="Write queue memory"
            options={[
              { value: 'auto', label: 'Automatic' },
              { value: 'fixed', label: 'Fixed' },
            ]}
            value={fixed ? 'fixed' : 'auto'}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(next) => {
              const mib =
                typeof stored.value === 'number' ? stored.value / MIB : MIN_WRITE_QUEUE_MIB;
              scope.setDraft(
                path,
                next === 'auto'
                  ? { wire: null, complete: true, inherit: true }
                  : { text: String(mib), wire: mib * MIB, complete: true },
              );
            }}
          />
        )}
      </SettingRow>
      {fixed && (
        <RevealedNumber
          scope={scope}
          path={path}
          label="Write queue memory size"
          unit="MiB"
          min={MIN_WRITE_QUEUE_MIB}
          text={edit?.text ?? (typeof value === 'number' ? String(value / MIB) : '')}
          onText={(text) => {
            const mib = text.trim() !== '' && Number.isInteger(Number(text)) ? Number(text) : null;
            scope.setDraft(path, {
              text,
              wire: mib === null ? null : mib * MIB,
              complete: mib !== null,
            });
          }}
        />
      )}
    </>
  );
}

export function StorageTab({
  scope,
  health,
  idBase,
}: SectionProps & { health: Health | null; idBase: string }) {
  return (
    <TabPanel idBase={idBase} value="storage" className={styles.tabStack}>
      <SettingGroup>
        <StorageFigures health={health} />
      </SettingGroup>
      <SectionForm scope={scope} name="Storage">
        <SpaceCard scope={scope} health={health} />
        <StorageAdvancedCard scope={scope} />
      </SectionForm>
    </TabPanel>
  );
}

export function SpaceCard({ scope, health }: SectionProps & { health: Health | null }) {
  return (
    <SettingGroup title="Space">
      <SpaceLimit scope={scope} health={health} />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="storage.slow_disk_priority"
        label="When the disk is too slow"
        info="Receiving never waits for the disk. When the write queues are full, one stream gives way first; its footage is marked “disk too slow” on the timeline."
        look="radios"
        choices={[
          { value: 'protect_low_quality', label: 'Protect low quality' },
          { value: 'protect_high_quality', label: 'Protect high quality' },
          { value: 'equal', label: 'Equal' },
        ]}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="storage.locked_share_warning_percent"
        label="Warn about locked clips at"
        info="Locked clips are never deleted and count against the space limit. A warning shows when they pass this share of it."
        unit="%"
        min={1}
        max={100}
        step="any"
      />
    </SettingGroup>
  );
}

const ADVANCED_STORAGE = ['storage.write_queue_budget_bytes'];

export function StorageAdvancedCard({ scope, open = false }: AdvancedProps) {
  return (
    <Collapsible
      title="Advanced"
      variant="card"
      defaultOpen={open}
      forceOpen={refused(scope, ADVANCED_STORAGE) || asked(scope, ADVANCED_STORAGE)}
    >
      <WriteQueueBudget scope={scope} />
    </Collapsible>
  );
}

export function RetentionTab({
  scope,
  health,
  idBase,
}: SectionProps & { health: Health | null; idBase: string }) {
  return (
    <TabPanel idBase={idBase} value="retention">
      <SectionForm scope={scope} name="Retention">
        <RetentionCard scope={scope} health={health} />
      </SectionForm>
    </TabPanel>
  );
}

const RETENTION_STRATEGIES = [
  { value: 'space', label: 'By space' },
  { value: 'days', label: 'By time' },
];

export function RetentionCard({ scope, health = null }: SectionProps & { health?: Health | null }) {
  const [asking, setAsking] = useState<number | null>(null);
  // A choice not yet saved already decides what the card shows.
  const strategy: RetentionStrategy =
    current(scope, 'retention.strategy') === 'days' ? 'days' : 'space';
  return (
    <SettingGroup title="How long footage is kept">
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="retention.strategy"
        label="Keep footage"
        info={STRATEGY_INFO}
        choices={RETENTION_STRATEGIES}
        onChoose={(next) => {
          if (next !== 'days' || strategy === 'days') return true;
          // Going to the fixed days deletes what is older than them at the next pass: say how much first.
          const total = current(scope, 'retention.total_days');
          const high = current(scope, 'retention.high_quality_days');
          const days = typeof total === 'number' ? total : 30;
          const mainDays =
            current(scope, 'retention.tiered') === true && typeof high === 'number' ? high : days;
          const bytes = footageOlderThan(
            health?.storage?.streams ?? [],
            mainDays,
            days,
            Date.now(),
          );
          if (bytes < 1e9 / 10) return true;
          setAsking(bytes);
          return false;
        }}
      />
      {/* The whole before the part: how the cameras share the disk, right under the mode, before any camera's rows. */}
      {strategy === 'space' && <CameraSharingRow scope={scope} />}
      {asking !== null && (
        <ConfirmDialog
          title="Delete older footage?"
          confirmLabel="Use By time"
          destructive
          onConfirm={() => {
            scope.setDraft('retention.strategy', { wire: 'days', complete: true });
            setAsking(null);
          }}
          onCancel={() => {
            setAsking(null);
          }}
        >
          Footage older than {days(scope)} days, about {formatBytes(asking)}, will be deleted at the
          next pass after this is saved.
        </ConfirmDialog>
      )}
      {health?.storage && (
        <div className={styles.overviewRow}>
          <StorageOverview storage={health.storage} format={formatSize} />
          <CasesSpace storage={health.storage} />
        </div>
      )}
      {strategy === 'space' ? (
        <>
          <AutomaticRetentionRows scope={scope} layer="global" health={health} />
          <SettingNote icon={Info}>
            Cameras with their own retention override these.{' '}
            <a href={`${areaHref('settings')}/cameras`} className={styles.link}>
              Settings › Cameras
            </a>
          </SettingNote>
        </>
      ) : (
        <FixedDaysRows scope={scope} layer="global" health={health} />
      )}
      {/* Each camera's figures, under either strategy, after Kept footage and its Space split (the page reads the
          bar, what is kept, how the room is divided, then each camera): the whole list the bar's popover leaves out. */}
      {health?.storage && health.storage.streams.length > 0 && (
        <StoragePerCamera
          storage={health.storage}
          refresh={scope.savedCount}
          eventLogDays={eventLogDays(scope)}
        />
      )}
    </SettingGroup>
  );
}
