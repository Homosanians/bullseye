import { Info, Search } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import inputStyles from '../../components/TextInput.module.css';
import type { Health, HealthAlert, RetentionStrategy } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { Collapsible } from '../../components/Collapsible';
import { InfoTip } from '../../components/InfoTip';
import { NumberField } from '../../components/NumberField';
import { areaHref } from '../areas';
import { RadioGroup } from '../../components/Radio';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import {
  RowHighlightContext,
  SettingGroup,
  SettingNote,
  SettingRow,
} from '../../components/SettingRow';
import { Severity } from '../../components/Severity';
import { Switch } from '../../components/Switch';
import { Table, type TableColumn } from '../../components/Table';
import { TabPanel } from '../../components/Tabs';
import { applyThemeChoice, useTheme, type ThemeChoice } from '../../theme';
import { usePermissions } from '../../api/permissions';
import { TalkSettingsPanel } from '../../audio/talk/TalkSettingsPanel';
import { formatLastEvent } from '../format';
import {
  EVENT_TYPES_TIP,
  EventTypeSettings,
  MOTION_EVENT_SENSITIVITY_LABEL,
} from './EventKindSettings';
import { AutomaticRetentionRows } from './RetentionAutomatic';
import { EVENT_FOOTAGE_PATHS, EventFootageRows } from './RetentionEvents';
import { StorageOverview } from './StorageOverview';
import { StoragePerCamera } from './StoragePerCamera';
import { formatBytes as formatSize } from '../dashboardFacts';
import { footageOlderThan } from './retentionPreview';
import { EVENT_LEAD_IN_INFO, EVENT_LEAD_IN_LABEL, EVENT_LEAD_IN_PATH } from './eventLeadInText';
import { TALK_VOLUME_INFO } from './talkText';
import {
  WANTED_AUDIO_INFO,
  WANTED_CAMERA_SETTINGS_INFO,
  WANTED_EMPTY,
  WANTED_VIDEO_INFO,
} from './wantedText';
import {
  AUDIO_RETENTION_INFO,
  AUDIT_LOG_DAYS_INFO,
  AUDIT_LOG_MIN_DAYS,
  EVENT_LOG_DAYS_INFO,
  EVENT_LOG_MIN_DAYS,
  LOG_MAX_DAYS,
  STRATEGY_INFO,
} from './retentionText';
import { settingDefault } from '../../api/settingDefaults';
import {
  AUDIO_CODEC_PATH,
  AUDIO_CODECS,
  VIDEO_CODEC_PATH,
  VIDEO_CODECS,
} from '../../api/wantedCodecs';
import {
  DIM_INFO,
  FIT_CHOICES,
  FIT_INFO,
  FOLLOW_INFO,
  LABEL_CHOICES,
  LABELS_INFO,
} from '../liveOptions';
import {
  caption,
  ChoiceSetting,
  choiceText,
  current,
  DurationSetting,
  LONG_DURATION_UNITS,
  NumberSetting,
  OnOffSetting,
  parseNumber,
  RankedListSetting,
  RevealedNumber,
  type Layer,
} from './fields';
import { SectionForm, type SettingPlace } from './SectionForm';
import { ModuleSettings } from '../../modules/ModuleSettings';
import { moveModeChoices } from './ptzMoveModes';
import { TIME_PATHS } from './TimeSection';
import {
  DETECTION_LABELS,
  DETECTION_PATHS,
  MODEL_LABEL,
  MODEL_PATH,
  WEAK_PATHS,
} from './DetectionSettings';
import { english } from '../../i18n/generated/english';
import { UPDATES_PATHS, UpdatesCard } from './UpdatesSection';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

export interface SectionProps {
  scope: SettingsScope;
}

/** Whether any of these settings is refused: its collapsed section then opens. */
const refused = (scope: SettingsScope, paths: readonly string[]) =>
  paths.some((path) => scope.errors[path] !== undefined);

/** Whether one of these settings' rows is asked to take the focus (a search result's jump). */
const asked = (scope: SettingsScope, paths: readonly string[]) =>
  scope.focusRequest !== null && paths.includes(scope.focusRequest);

interface AdvancedProps extends SectionProps {
  /** Opens at first, as in search results; it can still be closed. */
  open?: boolean;
}

/** The days the fixed days keep everything for, as the page shows them now. */
function days(scope: SettingsScope): number {
  const total = current(scope, 'retention.total_days');
  return typeof total === 'number' ? total : 30;
}

/** Writes bytes as a person reads them: "1.2 TB", "640 GB". */
export function formatBytes(bytes: number): string {
  if (bytes >= 1e12) return `${(Math.round(bytes / 1e11) / 10).toString()} TB`;
  return `${Math.round(bytes / 1e9).toString()} GB`;
}

const RECORDING_MODES = [
  { value: 'always', label: 'Always' },
  { value: 'events_only', label: 'Events only' },
  { value: 'never', label: 'Never' },
];

const STREAMS = [
  { value: 'both', label: 'Both' },
  { value: 'main', label: 'Main only' },
  { value: 'sub', label: 'Sub only' },
];

// ---------- Recording ----------

export const RECORDING_PATHS = [
  'recording.mode',
  'events.hold_window',
  'recording.streams',
  'recording.audio',
  'recording.audio_retention_days',
  'audio.talk_volume',
  'events.pre_roll',
  'events.post_roll',
  'playback.event_lead_in',
  'recording.segment_length',
  'events.max_duration',
  'streams.main.silence_timeout',
  'streams.sub.silence_timeout',
  'cameras.timestamps',
] as const;

// ---------- Events ----------

/** Settings › Events: every source's event types and each source's own options. */
export const EVENTS_PATHS = [
  // Every kind's own setting, `events.record.<source>.<kind>` (see `ownsPath`).
  'events.record.*',
  'detection.motion_event_sensitivity',
] as const;

const AUDIO_RETENTION_PATH = 'recording.audio_retention_days';

/**
 * The video's retention the audio's may not pass (D18): the total days under fixed days, the age
 * limit under the automatic retention when one is set, else none.
 */
function videoRetentionDays(scope: SettingsScope, strategy: RetentionStrategy): number | null {
  const days = current(scope, strategy === 'days' ? 'retention.total_days' : 'retention.max_days');
  return typeof days === 'number' ? days : null;
}

/**
 * `recording.audio_retention_days`: off is the video's retention; on, a number of days that is at
 * most the video's. The row refuses a longer one before it is saved.
 */
function AudioRetentionRow({
  scope,
  layer,
  strategy,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: RetentionStrategy;
}) {
  const { t } = useTranslation('core');
  const stored = scope.stored(AUDIO_RETENTION_PATH);
  if (!stored) return null;
  const value = current(scope, AUDIO_RETENTION_PATH);
  const edit = scope.draft[AUDIO_RETENTION_PATH];
  // As the age limit is: an edit decides by its kind (an emptied field stays a field), else what is stored.
  const on = edit && !edit.inherit ? edit.text !== undefined : value !== null;
  const text = edit?.text ?? (typeof value === 'number' ? String(value) : '');
  const video = videoRetentionDays(scope, strategy);
  const typed = parseNumber(text);
  const tooLong = on && typed !== null && video !== null && typed > video;
  const set = (next: string) => {
    const days = parseNumber(next);
    scope.setDraft(AUDIO_RETENTION_PATH, {
      text: next,
      wire: days,
      complete: days !== null && (video === null || days <= video),
    });
  };
  return (
    <SettingRow
      label="Audio retention"
      labelFor="group"
      info={AUDIO_RETENTION_INFO}
      kind="choice"
      summary={on ? t('settingRow.days', { count: Number(text) }) : t('settingRow.sameAsVideo')}
      path={AUDIO_RETENTION_PATH}
      error={
        tooLong
          ? `At most the video's retention, ${String(video)} days.`
          : scope.errors[AUDIO_RETENTION_PATH]
      }
      {...caption(scope, layer, AUDIO_RETENTION_PATH, 'Audio retention', (shown) =>
        typeof shown === 'number' ? `${String(shown)} days` : 'same as the video',
      )}
    >
      {(ids) => (
        <div className={styles.inline}>
          <Switch
            label="Remove audio sooner than the video"
            hideLabel
            checked={on}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(next) => {
              if (next) {
                set(String(Math.min(7, video ?? 7)));
              } else {
                scope.setDraft(AUDIO_RETENTION_PATH, { wire: null, complete: true });
              }
            }}
          />
          {on && (
            <NumberField
              label="Audio retention in days"
              hideLabel
              unit="days"
              min={1}
              max={video ?? undefined}
              value={text}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={set}
            />
          )}
        </div>
      )}
    </SettingRow>
  );
}

/** Recording rows shared by the global page and a camera's panel. */
export function RecordingRows({
  scope,
  layer,
  strategy,
}: {
  scope: SettingsScope;
  layer: Layer;
  /** The box's retention strategy, which says what the video's retention is; the scope's own when not given. */
  strategy?: RetentionStrategy;
}) {
  const { t } = useTranslation('core');
  const how: RetentionStrategy =
    strategy ?? (current(scope, 'retention.strategy') === 'days' ? 'days' : 'space');
  return (
    <>
      <ChoiceSetting
        scope={scope}
        layer={layer}
        path="recording.mode"
        label="Recording mode"
        info={t('recordingMode.info')}
        choices={RECORDING_MODES}
      >
        {current(scope, 'recording.mode') === 'events_only' && (
          <DurationSetting
            scope={scope}
            layer={layer}
            path="events.hold_window"
            label={t('recordingMode.holdLabel')}
            info={t('recordingMode.holdInfo')}
            min={120}
            max={86_400}
          />
        )}
      </ChoiceSetting>
      <ChoiceSetting
        scope={scope}
        layer={layer}
        path="recording.streams"
        label="Streams recorded"
        info="Main is the full-quality stream; sub is the small one the live grid uses."
        choices={STREAMS}
      />
      <OnOffSetting
        scope={scope}
        layer={layer}
        path="recording.audio"
        label="Record audio"
        info="Footage recorded before this was switched on has no sound."
      />
      <AudioRetentionRow scope={scope} layer={layer} strategy={how} />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="audio.talk_volume"
        label="Talk volume"
        info={TALK_VOLUME_INFO}
        unit="%"
        min={1}
        max={100}
        step="any"
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="events.pre_roll"
        label="Pre-roll"
        min={0}
        max={600}
      />
      <DurationSetting
        scope={scope}
        layer={layer}
        path="events.post_roll"
        label="Post-roll"
        min={0}
        max={600}
      />
      <LongestEventSetting scope={scope} layer={layer} />
    </>
  );
}

/** Whose timestamps a camera's footage gets (Task 69). A camera can set its own. */
export const TIMESTAMPS_CHOICES = [
  { value: 'auto', label: 'Auto' },
  { value: 'camera', label: "Camera's own" },
  { value: 'arrival', label: 'Arrival' },
];

export const TIMESTAMPS_INFO =
  "Which clock the footage follows. Auto: the camera's own, and when its clock is found to run at the wrong rate (certain cameras stamp a minute as half a minute, which leaves holes in the footage and makes live view fall behind) it is corrected to keep pace with the wall clock. Camera's own: always trust the camera, whatever its clock does. Arrival: stamp the frames by when they arrive, for a camera whose clock is of no use.";

const ADVANCED_RECORDING = [
  'streams.main.silence_timeout',
  'streams.sub.silence_timeout',
  'cameras.timestamps',
];

/** The cards of a page are components of their own, so the settings search can show one alone. */
export function RecordingMainCard({ scope }: SectionProps) {
  return (
    <SettingGroup>
      <RecordingRows scope={scope} layer="global" />
      <NumberSetting
        scope={scope}
        layer="global"
        path={EVENT_LEAD_IN_PATH}
        label={EVENT_LEAD_IN_LABEL}
        info={EVENT_LEAD_IN_INFO}
        unit="s"
        min={0}
        max={30}
      />
      <DurationSetting
        scope={scope}
        layer="global"
        path="recording.segment_length"
        label="Segment length"
        info="Footage is written in files of this length. Shorter files lose less in a power cut; longer ones are fewer files."
        min={2}
        max={600}
      />
    </SettingGroup>
  );
}

export const LONGEST_EVENT_INFO =
  'Some cameras never say an event has ended, or say it hours late. An event still open after this long is ended here; a new detection after that starts a new event. From 5 seconds to 2 hours.';

/** `events.max_duration`, kept in seconds and typed in seconds, minutes or hours. Shared by the global page and a camera's panel. */
export function LongestEventSetting({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  return (
    <DurationSetting
      scope={scope}
      layer={layer}
      path="events.max_duration"
      label="Longest event"
      info={LONGEST_EVENT_INFO}
      min={5}
      max={7200}
    />
  );
}

export function RecordingSection({ scope }: SectionProps) {
  return (
    <SectionForm scope={scope} name="Recording">
      <RecordingMainCard scope={scope} />
      <RecordingAdvancedCard scope={scope} />
    </SectionForm>
  );
}

/**
 * Settings › Events' card: the event types of every source in one table (Detect),
 * and each source's own options under its group. Alerts and kept footage are the filters' on the
 * Events page (F8 item 7), a link under the table.
 */
export function EventTypesCard({ scope }: SectionProps) {
  return (
    <SettingGroup title="Event types" info={EVENT_TYPES_TIP}>
      <EventTypeSettings scope={scope} layer="global" />
    </SettingGroup>
  );
}

export function EventsSection({ scope }: SectionProps) {
  return (
    <SectionForm scope={scope} name="Events">
      <EventTypesCard scope={scope} />
      <ModuleSettings target="events" scope={scope} />
    </SectionForm>
  );
}

/** An Advanced card opens for a refused setting in it or a row asked for; `open` opens it at first. */
export function RecordingAdvancedCard({ scope, open = false }: AdvancedProps) {
  return (
    <Collapsible
      title="Advanced"
      variant="card"
      defaultOpen={open}
      forceOpen={refused(scope, ADVANCED_RECORDING) || asked(scope, ADVANCED_RECORDING)}
    >
      <DurationSetting
        scope={scope}
        layer="global"
        path="streams.main.silence_timeout"
        label="Main stream silence"
        info="How long the main stream may send nothing before its session is restarted."
        min={1}
        max={3600}
      />
      <DurationSetting
        scope={scope}
        layer="global"
        path="streams.sub.silence_timeout"
        label="Sub stream silence"
        info="How long the sub stream may send nothing before its session is restarted."
        min={1}
        max={3600}
      />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="cameras.timestamps"
        label="Camera clock"
        info={TIMESTAMPS_INFO}
        choices={TIMESTAMPS_CHOICES}
      />
    </Collapsible>
  );
}

// ---------- Storage & Retention ----------

/** What a camera overrides of the fixed days. */
export const FIXED_DAYS_PATHS = [
  'retention.total_days',
  'retention.tiered',
  'retention.high_quality_days',
] as const;

/** What a camera overrides of the automatic retention (the strategy itself is the box's), and its event footage under either. */
export const CAMERA_RETENTION_PATHS = [
  ...FIXED_DAYS_PATHS,
  'retention.high_quality_share',
  'retention.quality_split',
  'retention.max_days',
  ...EVENT_FOOTAGE_PATHS,
] as const;

export const RETENTION_PATHS = [
  'retention.strategy',
  'retention.camera_sharing',
  ...CAMERA_RETENTION_PATHS,
] as const;

export const STORAGE_PATHS = [
  'storage.space_limit_percent',
  'storage.space_limit_bytes',
  'storage.slow_disk_priority',
  'storage.locked_share_warning_percent',
  'storage.write_queue_budget_bytes',
] as const;

/**
 * Retention rows shared by the global page and a camera's panel. Under the automatic strategy a
 * camera has its slider and its age limit; under the fixed days, the days.
 */
export function RetentionRows({
  scope,
  layer,
  strategy = 'days',
  cameraId,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy?: RetentionStrategy;
  cameraId?: string;
}) {
  if (strategy === 'space') {
    return (
      <>
        <AutomaticRetentionRows scope={scope} layer={layer} cameraId={cameraId} />
        {layer === 'camera' && <FixedDaysDisclosure scope={scope} layer={layer} />}
      </>
    );
  }
  return <FixedDaysRows scope={scope} layer={layer} />;
}

/**
 * The fixed-day rows while the retention is automatic: collapsed, greyed and not editable, the same on the
 * global page and in a camera's panel.
 */
function FixedDaysDisclosure({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  // A search that found a fixed-days row opens the disclosure that holds it.
  const highlight = useContext(RowHighlightContext);
  const searched = FIXED_DAYS_PATHS.some((path) => highlight?.rows.has(path));
  return (
    <Collapsible title="Show fixed-day settings (kept, not in use)" forceOpen={searched}>
      <fieldset disabled className={styles.notApplied}>
        <legend className="sr-only">Fixed days, not used while the retention is automatic</legend>
        {/* Event footage has its own group under automatic retention: it is left out here. */}
        <FixedDaysRows scope={scope} layer={layer} events={false} />
      </fieldset>
    </Collapsible>
  );
}

/** The fixed days: today's rows. Without `events`, the event footage rows are left out. */
function FixedDaysRows({
  scope,
  layer,
  events = true,
  health,
}: {
  scope: SettingsScope;
  layer: Layer;
  events?: boolean;
  /** The global page's health, for the event footage cost line; read by the rows otherwise. */
  health?: Health | null;
}) {
  const total = current(scope, 'retention.total_days');
  return (
    <>
      <NumberSetting
        scope={scope}
        layer={layer}
        path="retention.total_days"
        label="Total days"
        info="How long anything recorded is kept. When the space limit fills first, the oldest footage goes first, across all cameras."
        unit="days"
        min={1}
      />
      <OnOffSetting
        scope={scope}
        layer={layer}
        path="retention.tiered"
        label="High quality for fewer days"
        info="Keeps the main stream for fewer days than the sub stream: the newest days in full quality, older ones in low quality only."
      >
        <NumberSetting
          scope={scope}
          layer={layer}
          path="retention.high_quality_days"
          label="High-quality days"
          info="How long the main stream is kept. At most the total days."
          unit="days"
          min={1}
          max={typeof total === 'number' ? total : undefined}
        />
      </OnOffSetting>
      {/* Event footage, in its own group: its mode applies under fixed days too. */}
      {events && <EventFootageRows scope={scope} layer={layer} strategy="days" health={health} />}
    </>
  );
}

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
          <p>The space limit holds about {Math.round(storage.reachDays)} days of footage.</p>
        )}
        {storage.audioSpaceFreed === false && <p>Expired audio frees no space on this disk.</p>}
        {short && (
          <p className={styles.warning}>
            That is fewer than the {storage.totalDays} days asked for: when space runs out, the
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
  { value: 'space', label: 'Automatic (by space)' },
  { value: 'days', label: 'Fixed days' },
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
      {asking !== null && (
        <ConfirmDialog
          title="Delete older footage?"
          confirmLabel="Use fixed days"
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
      {/* Each camera's figures, under either strategy: the whole list the bar's popover leaves out. */}
      {health?.storage && health.storage.streams.length > 0 && (
        <StoragePerCamera storage={health.storage} />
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
          <FixedDaysDisclosure scope={scope} layer="global" />
        </>
      ) : (
        <FixedDaysRows scope={scope} layer="global" health={health} />
      )}
    </SettingGroup>
  );
}

// ---------- General ----------

export const GENERAL_PATHS = [
  'privacy.jurisdiction',
  'liveview.seamless_tiles',
  'liveview.quality',
  'liveview.labels',
  'liveview.dim_when_catching_up',
  'liveview.thumbnails_follow_playback',
  'liveview.fit',
] as const;

const THEMES: { value: ThemeChoice; label: string }[] = [
  { value: 'system', label: 'System' },
  { value: 'light', label: 'Light' },
  { value: 'dark', label: 'Dark' },
];

export function GeneralSection({ scope }: SectionProps) {
  // The live view and privacy are the box's settings, an admin's; anyone else sees this browser's own
  // cards.
  const { isAdmin } = usePermissions();
  return (
    <>
      <ThemeCard />
      <TalkCard />
      {isAdmin && (
        <SectionForm scope={scope} name="General">
          <LiveViewCard scope={scope} />
          <GeneralPrivacyCard scope={scope} />
          <ModuleSettings target="general" scope={scope} />
        </SectionForm>
      )}
    </>
  );
}

/** Which stream the live view plays (Task 52). A camera can set its own. */
export const LIVE_QUALITY_CHOICES = [
  { value: 'auto', label: 'Auto' },
  { value: 'high', label: 'High' },
  { value: 'low', label: 'Low' },
];

export const LIVE_QUALITY_INFO =
  'Which stream the live view plays. Auto: the sub stream in the grid and the main stream in the large view. High: the main stream everywhere, the grid included; many cameras at once may be more than the browser can decode. Low: the sub stream everywhere, the large view included; the LQ and HQ buttons still switch for the moment. Thumbnails beside the large view always play the sub stream. A camera with one stream plays what it has.';

export const SEAMLESS_TILES_INFO =
  'The live grid has no gaps, rounded corners or padding: the pictures touch, like a video wall. Names and states still sit over each picture.';

/** Settings › General › Live view: how the live grid looks and which stream it plays. */
export function LiveViewCard({ scope }: SectionProps) {
  return (
    <SettingGroup title="Live view">
      <OnOffSetting
        scope={scope}
        layer="global"
        path="liveview.seamless_tiles"
        label="Seamless tiles"
        info={SEAMLESS_TILES_INFO}
      />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="liveview.quality"
        label="Live quality"
        info={LIVE_QUALITY_INFO}
        choices={LIVE_QUALITY_CHOICES}
      />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="liveview.labels"
        label="Labels"
        info={LABELS_INFO}
        choices={LABEL_CHOICES}
      />
      <OnOffSetting
        scope={scope}
        layer="global"
        path="liveview.dim_when_catching_up"
        label="Dim the picture while catching up"
        info={DIM_INFO}
      />
      <OnOffSetting
        scope={scope}
        layer="global"
        path="liveview.thumbnails_follow_playback"
        label="Thumbnails follow the playback time"
        info={FOLLOW_INFO}
      />
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="liveview.fit"
        label="Picture"
        info={FIT_INFO}
        choices={FIT_CHOICES}
      />
    </SettingGroup>
  );
}

export function ThemeCard() {
  const { choice } = useTheme();
  return (
    <SettingGroup variant="plain">
      <SettingRow
        label="Theme"
        labelFor="group"
        info="Kept in this browser only. The switch at the top right flips between light and dark."
        kind="choice"
        summary={THEMES.find((one) => one.value === choice)?.label ?? choice}
      >
        <SegmentedControl
          label="Theme"
          options={THEMES}
          value={choice}
          onChange={(next) => {
            applyThemeChoice(next);
          }}
        />
      </SettingRow>
    </SettingGroup>
  );
}

/**
 * Settings › General › Talk: this browser's microphone and voice shaping for "Hold to talk", the
 * same panel as the one beside the button. Kept in this browser, as the theme is; shown to those
 * who may talk.
 */
export function TalkCard() {
  const permissions = usePermissions();
  if (!permissions.has('talk')) return null;
  return (
    <SettingGroup title="Talk">
      <TalkSettingsPanel layout="rows" />
    </SettingGroup>
  );
}

export function GeneralPrivacyCard({ scope }: SectionProps) {
  const { t } = useTranslation('core');
  const jurisdiction = scope.stored('privacy.jurisdiction');
  const preset = choiceText(current(scope, 'privacy.jurisdiction')) || 'none';
  return (
    <SettingGroup variant="plain">
      {jurisdiction && (
        <SettingRow
          label="Jurisdiction preset"
          labelFor="group"
          info="A preset suggests starting values for privacy settings where you live. Presets are not checked by a lawyer yet; going beyond one asks you first."
          path="privacy.jurisdiction"
          error={scope.errors['privacy.jurisdiction']}
          kind="choice"
          summary={preset === 'none' ? t('settingRow.noPreset') : preset}
          {...caption(scope, 'global', 'privacy.jurisdiction', 'Jurisdiction preset')}
        >
          {(ids) => (
            <Select
              label="Jurisdiction preset"
              hideLabel
              variant="filled"
              leadingIcon={Search}
              className={styles.select}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              options={[
                { value: 'none', label: 'No preset' },
                ...(preset !== 'none' ? [{ value: preset, label: preset }] : []),
              ]}
              value={preset}
              onChange={(event) => {
                scope.setDraft('privacy.jurisdiction', {
                  wire: event.target.value,
                  complete: true,
                });
              }}
            />
          )}
        </SettingRow>
      )}
      <ModuleSettings target="general.privacy" scope={scope} />
    </SettingGroup>
  );
}

// ---------- Cameras: finding them and trusting their certificates ----------

export const CAMERAS_PATHS = [
  'discovery.multicast',
  'discovery.network_scan',
  'discovery.network_scan_range',
  'cameras.tls_trust',
  'ptz.return_home_after',
  'ptz.swap_axes',
  'ptz.invert_pan',
  'ptz.invert_tilt',
  'ptz.pad',
  'ptz.button_speed',
  'autotrack.enabled',
  'autotrack.lost_after',
  'autotrack.max_duration',
  'autotrack.dead_zone',
  'autotrack.cooldown',
  'autotrack.zoom',
  'autotrack.prefer_people',
  'autotrack.aim',
  'camera.prefer.video_codecs',
  'camera.prefer.audio_codecs',
] as const;

/** Certificate trust. There is no "accept any certificate". */
export const TLS_TRUST_CHOICES = [
  { value: 'trust_on_first_use', label: 'Trust on first use' },
  { value: 'require_trusted', label: 'Require a trusted certificate' },
];

export const TLS_TRUST_INFO =
  'Cameras reached over HTTPS often have a self-signed certificate. Trust on first use shows its fingerprint when the camera is added; once you trust it, only that certificate is accepted from the camera. Require a trusted certificate accepts only a certificate from an authority this server trusts.';

/** The network a scan covers: typed as text, empty for the box's own network. */
function ScanRangeSetting({ scope, suggested }: SectionProps & { suggested: string | null }) {
  const path = 'discovery.network_scan_range';
  const stored = scope.stored(path);
  if (!stored) return null;
  const label = 'Network to scan';
  const value = choiceText(current(scope, path));
  return (
    <SettingRow
      label={label}
      info="A local network such as 192.0.2.0/24, at most a /16; several may be separated by commas. Empty: the server's own network, or the one of its address in BULLSEYE_CERT_ADDRESSES."
      path={path}
      error={scope.errors[path]}
      {...caption(scope, 'global', path, label, (saved) =>
        choiceText(saved) === '' ? "the server's network" : choiceText(saved),
      )}
    >
      {(ids) => (
        <div
          className={`${inputStyles.input} ${ids.invalid ? inputStyles.invalid : ''} ${styles.select}`}
        >
          <input
            id={ids.controlId}
            name="network-scan-range"
            autoComplete="off"
            spellCheck={false}
            autoCapitalize="off"
            placeholder={suggested ?? '192.0.2.0/24'}
            aria-invalid={ids.invalid ? true : undefined}
            aria-describedby={ids.describedBy}
            value={value}
            onChange={(event) => {
              scope.setDraft(path, {
                text: event.target.value,
                wire: event.target.value.trim(),
                complete: true,
              });
            }}
          />
        </div>
      )}
    </SettingRow>
  );
}

/** Settings › Cameras › Finding cameras: how Add camera looks for cameras. */
export function FindingCamerasCard({ scope }: SectionProps) {
  const api = useApi();
  const [suggested, setSuggested] = useState<string | null>(null);
  useEffect(() => {
    let current = true;
    api.getScanNetworks().then(
      (networks) => {
        if (current) setSuggested(networks.suggested);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);
  return (
    <SettingGroup title="Finding cameras">
      <OnOffSetting
        scope={scope}
        layer="global"
        path="discovery.multicast"
        label="Multicast discovery"
        info="Add camera asks the network for ONVIF cameras (WS-Discovery). It does not cross subnets, or a container's bridge network."
      />
      <OnOffSetting
        scope={scope}
        layer="global"
        path="discovery.network_scan"
        label="Whole network scan"
        info="Add camera also scans every address of the network below for ONVIF cameras when it opens. Off, the scan stays a button in Add camera."
      />
      <ScanRangeSetting scope={scope} suggested={suggested} />
    </SettingGroup>
  );
}

/** Settings › Cameras › Certificates: how a camera's HTTPS certificate is trusted. */
export function CertificatesCard({ scope }: SectionProps) {
  return (
    <SettingGroup title="Certificates">
      <ChoiceSetting
        scope={scope}
        layer="global"
        path="cameras.tls_trust"
        label="Certificate trust"
        info={TLS_TRUST_INFO}
        look="radios"
        choices={TLS_TRUST_CHOICES}
      />
    </SettingGroup>
  );
}

/** The wanted camera settings: ordered codec lists, global with a per-camera override, empty unless set. */
export function WantedCameraRows({ scope, layer }: SectionProps & { layer: Layer }) {
  return (
    <>
      <RankedListSetting
        scope={scope}
        layer={layer}
        path={VIDEO_CODEC_PATH}
        label="Video codecs"
        info={WANTED_VIDEO_INFO}
        choices={VIDEO_CODECS}
        empty={WANTED_EMPTY}
      />
      <RankedListSetting
        scope={scope}
        layer={layer}
        path={AUDIO_CODEC_PATH}
        label="Audio codecs"
        info={WANTED_AUDIO_INFO}
        choices={AUDIO_CODECS}
        empty={WANTED_EMPTY}
      />
    </>
  );
}

/** Settings › Cameras › Wanted camera settings: the global lists every camera follows unless it has its own. */
export function WantedCameraSettingsCard({ scope }: SectionProps) {
  return (
    <SettingGroup title="Wanted camera settings" info={WANTED_CAMERA_SETTINGS_INFO}>
      <WantedCameraRows scope={scope} layer="global" />
    </SettingGroup>
  );
}

export const RETURN_HOME_INFO =
  'A PTZ camera goes back to its home position after this many seconds without anyone controlling it. 0 means never. It gives way to anyone who takes control.';

/** The return-home row: one global value, which a camera can override. */
export function ReturnHomeSetting({ scope, layer }: SectionProps & { layer: Layer }) {
  return (
    <DurationSetting
      scope={scope}
      layer={layer}
      path="ptz.return_home_after"
      label="Return home after idle"
      info={RETURN_HOME_INFO}
      min={0}
      max={3600}
    />
  );
}

export const PTZ_PAD_INFO =
  'The PTZ control over the picture: a joystick you drag, or buttons for up, down, left, right, zoom and home. A button moves the camera while you hold it and stops it when you let go; a quick press still moves it for a moment. A camera that takes only steps always shows the buttons.';

export const PTZ_PAD_CHOICES = [
  { value: 'joystick', label: 'Joystick' },
  { value: 'buttons', label: 'Buttons' },
];

export const PTZ_MOVE_MODE_INFO =
  'How a click on the picture (click to move) moves the camera. The PTZ buttons do not use it: they move the camera from the moment one is pressed until it is let go. Auto takes the best the camera has. FOV moves by a share of the view, for a camera that has that space; Absolute goes to a position worked out from where the camera points; once Calibrate click to move has measured the camera, Auto takes Absolute. It is set per camera, since it depends on the camera; a mode the camera lacks is refused.';

export const PTZ_PAN_SHARE_INFO =
  'The share of the pan range the camera’s widest picture spans, 0.01 to 1. The Absolute move mode uses it to aim a click, and so does Auto once both shares are set. Empty: the built-in 0.25. Calibrate click to move measures it.';

export const PTZ_TILT_SHARE_INFO =
  'The share of the tilt range the camera’s widest picture spans, 0.01 to 1. The Absolute move mode uses it to aim a click, and so does Auto once both shares are set. Empty: the built-in 0.15. Calibrate click to move measures it.';

export const PTZ_BUTTON_SPEED_INFO =
  '0.1 to 1: how fast a held PTZ button moves the camera, 1 being the fastest. The joystick goes faster the further you drag it and does not use this.';

export const PTZ_SWAP_INFO =
  'For a camera whose up and down move it left and right. Pan and tilt trade places. The server applies this before it sends a move, for every screen.';

export const PTZ_INVERT_PAN_INFO =
  'For a camera that pans the wrong way: left and right trade places. The server applies this before it sends a move.';

export const PTZ_INVERT_TILT_INFO =
  'For a camera that tilts the wrong way: up and down trade places. The server applies this before it sends a move.';

/** True where the measured shares aim a click: the camera has Absolute, and its move mode is Absolute or Auto (unset is Auto). */
const aimsWithShares = (moveModes: readonly string[] | undefined, mode: string) =>
  moveModes?.includes('absolute') === true &&
  (mode === '' || mode === 'auto' || mode === 'absolute');

/** The rows that make a PTZ camera's controls fit the camera and the person: the pad, the speed of its buttons and how a click moves it. */
export function PtzControlRows({
  scope,
  layer,
  moveModes,
  calibrate,
}: SectionProps & {
  layer: Layer;
  /** The move modes this camera supports (its capabilities' `moveModes`); undefined from an older box. */
  moveModes?: readonly string[];
  /** A camera's "Calibrate click to move…", under the two shares it measures. */
  calibrate?: ReactNode;
}) {
  return (
    <>
      <ChoiceSetting
        scope={scope}
        layer={layer}
        path="ptz.pad"
        label="PTZ control"
        info={PTZ_PAD_INFO}
        choices={PTZ_PAD_CHOICES}
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path="ptz.button_speed"
        label="Button speed"
        info={PTZ_BUTTON_SPEED_INFO}
        unit="0.1 to 1"
        min={0.1}
        max={1}
        step={0.1}
      />
      {/* Per camera only: how a click moves a camera depends on the camera. */}
      {layer === 'camera' && (
        <ChoiceSetting
          scope={scope}
          layer={layer}
          path="ptz.move_mode"
          label="Move mode"
          info={PTZ_MOVE_MODE_INFO}
          choices={moveModeChoices(moveModes, choiceText(current(scope, 'ptz.move_mode')))}
          look="radios"
        />
      )}
      {/* Per camera only, as the move mode: what the widest picture spans, measured by the calibration. Shown only for the
          modes that aim with it, Absolute and Auto (which takes Absolute once both are measured), on a camera that has Absolute
         . */}
      {layer === 'camera' &&
        aimsWithShares(moveModes, choiceText(current(scope, 'ptz.move_mode'))) && (
          <>
            <NumberSetting
              scope={scope}
              layer={layer}
              path="ptz.view_pan_share"
              label="Picture width, share of pan"
              info={PTZ_PAN_SHARE_INFO}
              unit="0.01 to 1"
              min={0.01}
              max={1}
              step={0.01}
              placeholder="0.25, built in"
            />
            <NumberSetting
              scope={scope}
              layer={layer}
              path="ptz.view_tilt_share"
              label="Picture height, share of tilt"
              info={PTZ_TILT_SHARE_INFO}
              unit="0.01 to 1"
              min={0.01}
              max={1}
              step={0.01}
              placeholder="0.15, built in"
            />
            {calibrate}
          </>
        )}
    </>
  );
}

/** The settings that make a camera's controls go the way they say: not every setup needs them. */
export const PTZ_AXIS_PATHS = ['ptz.swap_axes', 'ptz.invert_pan', 'ptz.invert_tilt'];

/** The three switches that swap or invert a PTZ camera's axes. */
function PtzAxisRows({ scope, layer }: SectionProps & { layer: Layer }) {
  return (
    <>
      <OnOffSetting
        scope={scope}
        layer={layer}
        path="ptz.swap_axes"
        label="Swap up/down with left/right"
        info={PTZ_SWAP_INFO}
      />
      <OnOffSetting
        scope={scope}
        layer={layer}
        path="ptz.invert_pan"
        label="Invert left and right"
        info={PTZ_INVERT_PAN_INFO}
      />
      <OnOffSetting
        scope={scope}
        layer={layer}
        path="ptz.invert_tilt"
        label="Invert up and down"
        info={PTZ_INVERT_TILT_INFO}
      />
    </>
  );
}

/**
 * The axis switches of a PTZ card, last in it under a closed Advanced, globally and on a camera alike. It opens for a refused one or a jump to one; `open` opens it at first.
 */
export function PtzAxisAdvanced({ scope, layer, open = false }: AdvancedProps & { layer: Layer }) {
  return (
    <Collapsible
      title="Advanced"
      defaultOpen={open}
      forceOpen={refused(scope, PTZ_AXIS_PATHS) || asked(scope, PTZ_AXIS_PATHS)}
    >
      <PtzAxisRows scope={scope} layer={layer} />
    </Collapsible>
  );
}

/** Settings › Cameras › PTZ: what a PTZ camera does when nobody is steering it, and how its controls go. */
export function PtzCard({ scope, open = false }: AdvancedProps) {
  return (
    <SettingGroup title="PTZ">
      <ReturnHomeSetting scope={scope} layer="global" />
      <PtzControlRows scope={scope} layer="global" />
      <PtzAxisAdvanced scope={scope} layer="global" open={open} />
    </SettingGroup>
  );
}

// ---------- System ----------

const SEVERITY = { info: 1, warning: 3, error: 4 } as const;

export function SystemSection({
  scope,
  health,
  names,
}: SectionProps & { health: Health | null; names: ReadonlyMap<string, string> }) {
  // The time the relative ages are counted from: when the section was opened.
  const [now] = useState(() => Date.now());
  const alerts = health?.alerts ?? [];
  // Memoised, so the table draws only the rows that changed (see Table).
  const columns = useMemo<TableColumn<HealthAlert>[]>(
    () => [
      {
        key: 'severity',
        header: 'Severity',
        width: 96,
        render: (alert) => <Severity level={SEVERITY[alert.severity]} />,
      },
      { key: 'message', header: 'Alert', render: (alert) => alert.message },
      {
        key: 'camera',
        header: 'Camera',
        width: 140,
        render: (alert) => (alert.cameraId ? (names.get(alert.cameraId) ?? alert.cameraId) : '–'),
      },
      {
        key: 'since',
        header: 'Since',
        width: 160,
        render: (alert) => formatLastEvent(alert.since, now),
      },
    ],
    [names, now],
  );
  return (
    <>
      <SettingGroup title="Health">
        <div className={styles.storageHead}>
          <p
            className={`${styles.headline} ${
              health === null
                ? styles.headlineMuted
                : health.status === 'ok'
                  ? styles.headlineOk
                  : styles.headlineWarning
            }`}
          >
            {health === null
              ? 'The recorder cannot be asked right now.'
              : health.status === 'ok'
                ? 'Everything is working'
                : health.status === 'warning'
                  ? 'Something needs attention'
                  : 'Something is not working'}
          </p>
        </div>
        <div className={styles.tableWrap}>
          <Table
            label="Warnings"
            rowKey={(alert) => `${alert.kind}-${alert.cameraId ?? ''}-${alert.since}`}
            rows={alerts}
            empty="No warnings."
            columns={columns}
          />
        </div>
      </SettingGroup>
      <SectionForm scope={scope} name="System">
        <UpdatesCard scope={scope} />
        <LogsCard scope={scope} />
        <SessionLimitsCard scope={scope} />
      </SectionForm>
    </>
  );
}

/** The settings the System page edits: how long the logs keep their entries. Global only. */
export const SYSTEM_PATHS = ['logs.event_days', 'logs.audit_days'] as const;

export function LogsCard({ scope }: SectionProps) {
  // No log level row: it is set at start (BULLSEYE_LOG_LEVEL), not a setting of this page.
  if (SYSTEM_PATHS.every((path) => !scope.stored(path))) return null;
  return (
    <SettingGroup title="Logs">
      <NumberSetting
        scope={scope}
        layer="global"
        path="logs.event_days"
        label="Keep events for"
        info={EVENT_LOG_DAYS_INFO}
        unit="days"
        min={EVENT_LOG_MIN_DAYS}
        max={LOG_MAX_DAYS}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="logs.audit_days"
        label="Keep the audit log for"
        info={AUDIT_LOG_DAYS_INFO}
        unit="days"
        min={AUDIT_LOG_MIN_DAYS}
        max={LOG_MAX_DAYS}
      />
    </SettingGroup>
  );
}

/** How long a sign-in lasts (global only): sign out after inactivity, and the longest session. */
export const SESSION_PATHS = ['sessions.idle_limit', 'sessions.longest'] as const;

/** The shortest and longest either session setting takes, in seconds: 1 hour to 365 days. */
export const SESSION_LIMIT_MIN = 3600;
export const SESSION_LIMIT_MAX = 365 * 86_400;

export function SessionLimitsCard({ scope }: SectionProps) {
  const { t } = useTranslation('core');
  if (SESSION_PATHS.every((path) => !scope.stored(path))) return null;
  return (
    <SettingGroup title={t('sessionLimits.title')}>
      <DurationSetting
        scope={scope}
        layer="global"
        path="sessions.idle_limit"
        label={t('sessionLimits.idle')}
        info={t('sessionLimits.idleInfo')}
        min={SESSION_LIMIT_MIN}
        max={SESSION_LIMIT_MAX}
        units={LONG_DURATION_UNITS}
      />
      <DurationSetting
        scope={scope}
        layer="global"
        path="sessions.longest"
        label={t('sessionLimits.longest')}
        info={t('sessionLimits.longestInfo')}
        min={SESSION_LIMIT_MIN}
        max={SESSION_LIMIT_MAX}
        units={LONG_DURATION_UNITS}
      />
    </SettingGroup>
  );
}

/** A section whose server part is not built yet. */
export function LaterSection({ what }: { what: string }) {
  return (
    <Callout>{what} come in a later version of Bullseye. Nothing here can be set yet.</Callout>
  );
}

const RECORDING_WHERE = { where: 'Recording', href: `${areaHref('settings')}/recording` };
const EVENTS_WHERE = { where: 'Events', href: `${areaHref('settings')}/events` };
const STORAGE_WHERE = { where: 'Storage', href: `${areaHref('settings')}/storage/storage` };
const RETENTION_WHERE = { where: 'Retention', href: `${areaHref('settings')}/storage/retention` };
const GENERAL_WHERE = { where: 'General', href: `${areaHref('settings')}/general` };
const CAMERAS_WHERE = { where: 'Cameras', href: `${areaHref('settings')}/cameras` };
const TIME_WHERE = { where: 'Time', href: `${areaHref('settings')}/time` };
const NETWORK_WHERE = { where: 'Network', href: `${areaHref('settings')}/network` };
const SYSTEM_WHERE = { where: 'System', href: `${areaHref('settings')}/system` };
/** A place on Settings › Intelligence: the page's name, the link to the tab that draws the row. */
const intelligenceWhere = (tab: string) => ({
  where: 'Intelligence',
  href: `${areaHref('settings')}/intelligence/${tab}`,
});
const INTELLIGENCE_WHERE = intelligenceWhere('detection');
const MODELS_WHERE = intelligenceWhere('models');
const BUDGET_WHERE = intelligenceWhere('budget');

/** Where each global setting's row is: a refusal of one not in the page links to it. */
export const SETTING_PLACES: Readonly<Record<string, SettingPlace>> = {
  'recording.mode': { label: 'Recording mode', ...RECORDING_WHERE },
  'events.hold_window': { label: english.core.recordingMode.holdLabel, ...RECORDING_WHERE },
  'recording.streams': { label: 'Streams recorded', ...RECORDING_WHERE },
  'recording.audio': { label: 'Audio', ...RECORDING_WHERE },
  'recording.audio_retention_days': { label: 'Audio retention', ...RECORDING_WHERE },
  'camera.prefer.video_codecs': { label: 'Wanted video codecs', ...CAMERAS_WHERE },
  'camera.prefer.audio_codecs': { label: 'Wanted audio codecs', ...CAMERAS_WHERE },
  'audio.talk_volume': { label: 'Talk volume', ...RECORDING_WHERE },
  'events.pre_roll': { label: 'Pre-roll', ...RECORDING_WHERE },
  'events.post_roll': { label: 'Post-roll', ...RECORDING_WHERE },
  [EVENT_LEAD_IN_PATH]: { label: EVENT_LEAD_IN_LABEL, ...RECORDING_WHERE },
  'events.max_duration': { label: 'Longest event', ...RECORDING_WHERE },
  'recording.segment_length': { label: 'Segment length', ...RECORDING_WHERE },
  'streams.main.silence_timeout': { label: 'Main stream silence', ...RECORDING_WHERE },
  'streams.sub.silence_timeout': { label: 'Sub stream silence', ...RECORDING_WHERE },
  'cameras.timestamps': { label: 'Camera clock', ...RECORDING_WHERE },
  'retention.strategy': { label: 'Keep footage', ...RETENTION_WHERE },
  'retention.high_quality_share': { label: 'History or quality', ...RETENTION_WHERE },
  'retention.camera_sharing': { label: 'Cameras get', ...RETENTION_WHERE },
  'retention.quality_split': { label: 'The quality split', ...RETENTION_WHERE },
  'retention.max_days': { label: 'Age limit', ...RETENTION_WHERE },
  'retention.total_days': { label: 'Total days', ...RETENTION_WHERE },
  'retention.tiered': { label: 'High quality for fewer days', ...RETENTION_WHERE },
  'retention.high_quality_days': { label: 'High-quality days', ...RETENTION_WHERE },
  'retention.event_mode': { label: 'Event footage mode', ...RETENTION_WHERE },
  'retention.event_hq_days': { label: 'High-quality event days', ...RETENTION_WHERE },
  'retention.event_lq_days': { label: 'Low-quality event days', ...RETENTION_WHERE },
  'retention.event_space_percent': { label: 'Share of the space', ...RETENTION_WHERE },
  'retention.event_quality': { label: 'Event quality', ...RETENTION_WHERE },
  'retention.event_quality_own': { label: 'Quality split', ...RETENTION_WHERE },
  'retention.event_hq_share': { label: 'High-quality part', ...RETENTION_WHERE },
  'storage.space_limit_percent': { label: 'Space limit', ...STORAGE_WHERE },
  'storage.space_limit_bytes': { label: 'Space limit', ...STORAGE_WHERE },
  'storage.slow_disk_priority': { label: 'When the disk is too slow', ...STORAGE_WHERE },
  'storage.locked_share_warning_percent': {
    label: 'Warn about locked clips at',
    ...STORAGE_WHERE,
  },
  'storage.write_queue_budget_bytes': { label: 'Write queue memory', ...STORAGE_WHERE },
  'privacy.jurisdiction': { label: 'Jurisdiction preset', ...GENERAL_WHERE },
  'liveview.seamless_tiles': { label: 'Seamless tiles', ...GENERAL_WHERE },
  'liveview.quality': { label: 'Live quality', ...GENERAL_WHERE },
  'liveview.labels': { label: 'Labels', ...GENERAL_WHERE },
  'liveview.dim_when_catching_up': { label: 'Dim the picture while catching up', ...GENERAL_WHERE },
  'liveview.thumbnails_follow_playback': {
    label: 'Thumbnails follow the playback time',
    ...GENERAL_WHERE,
  },
  'liveview.fit': { label: 'Picture', ...GENERAL_WHERE },
  'discovery.multicast': { label: 'Multicast discovery', ...CAMERAS_WHERE },
  'discovery.network_scan': { label: 'Whole network scan', ...CAMERAS_WHERE },
  'discovery.network_scan_range': { label: 'Network to scan', ...CAMERAS_WHERE },
  'cameras.tls_trust': { label: 'Certificate trust', ...CAMERAS_WHERE },
  'ptz.return_home_after': { label: 'Return home after idle', ...CAMERAS_WHERE },
  'ptz.swap_axes': { label: 'Swap up/down with left/right', ...CAMERAS_WHERE },
  'ptz.invert_pan': { label: 'Invert left and right', ...CAMERAS_WHERE },
  'ptz.invert_tilt': { label: 'Invert up and down', ...CAMERAS_WHERE },
  'ptz.pad': { label: 'PTZ control', ...CAMERAS_WHERE },
  'ptz.button_speed': { label: 'Button speed', ...CAMERAS_WHERE },
  'health.stream_down_after': {
    label: 'Stream counts as down after',
    where: 'Notifications',
    href: `${areaHref('settings')}/notifications`,
  },
  'notifications.break_time': {
    label: 'Break between pushes',
    where: 'Notifications',
    href: `${areaHref('settings')}/notifications`,
  },
  'time.zone': { label: 'Time zone', ...TIME_WHERE },
  'time.clock_format': { label: 'Clock', ...TIME_WHERE },
  'time.date_format': { label: 'Date format', ...TIME_WHERE },
  'clock.sync': { label: 'Keep cameras on time', ...TIME_WHERE },
  'clock.ntp_server': { label: 'NTP server', ...TIME_WHERE },
  'network.public_url': { label: 'Public address', ...NETWORK_WHERE },
  'logs.event_days': { label: 'Keep events for', ...SYSTEM_WHERE },
  'logs.audit_days': { label: 'Keep the audit log for', ...SYSTEM_WHERE },
  'updates.check': { label: english.core.updates.check, ...SYSTEM_WHERE },
  'updates.channel': { label: english.core.updates.channel, ...SYSTEM_WHERE },
  'updates.check_interval': { label: english.core.updates.interval, ...SYSTEM_WHERE },
  'updates.auto': { label: english.core.updates.auto, ...SYSTEM_WHERE },
  'updates.window': { label: english.core.updates.window, ...SYSTEM_WHERE },
  'updates.min_age_days': { label: english.core.updates.minAge, ...SYSTEM_WHERE },
  'sessions.idle_limit': { label: english.core.sessionLimits.idle, ...SYSTEM_WHERE },
  'sessions.longest': { label: english.core.sessionLimits.longest, ...SYSTEM_WHERE },
  ...Object.fromEntries(
    DETECTION_PATHS.map((path) => [path, { label: DETECTION_LABELS[path], ...INTELLIGENCE_WHERE }]),
  ),
  'detection.motion_event_sensitivity': { label: MOTION_EVENT_SENSITIVITY_LABEL, ...EVENTS_WHERE },
  [MODEL_PATH]: { label: MODEL_LABEL, ...MODELS_WHERE },
  'detection.keep_weak': { label: english.core.detectionWeak.keep, ...INTELLIGENCE_WHERE },
  'detection.weak_floor': { label: english.core.detectionWeak.floor, ...INTELLIGENCE_WHERE },
  'detection.weak_days': { label: english.core.detectionWeak.days, ...INTELLIGENCE_WHERE },
  // The analysis budget (1f D6), drawn while a module of recorded footage is on.
  'analysis.tier2_hourly_seconds': {
    label: english.core.tier2.budget.hourly,
    ...BUDGET_WHERE,
  },
  'analysis.overnight_from': { label: english.core.tier2.budget.nightFrom, ...BUDGET_WHERE },
  'analysis.overnight_to': { label: english.core.tier2.budget.nightTo, ...BUDGET_WHERE },
  'analysis.overnight_seconds': { label: english.core.tier2.budget.night, ...BUDGET_WHERE },
};

/** The analysis budget's settings (1f D6), on Settings › Intelligence while a tier-2 module is on. */
export const BUDGET_PATHS = [
  'analysis.tier2_hourly_seconds',
  'analysis.overnight_from',
  'analysis.overnight_to',
  'analysis.overnight_seconds',
] as const;

/** The settings of the Notifications page. */
export const NOTIFICATIONS_PATHS = [
  'notifications.break_time',
  'health.stream_down_after',
  'health.flap_count',
  'health.flap_window',
  'health.lost_minutes_per_hour',
  'health.merge_within',
  'health.group_count',
  'health.group_window',
] as const;

/** The settings of the global layer's rows, by the section that shows them. */
export const SECTION_PATHS: Readonly<Record<string, readonly string[]>> = {
  general: GENERAL_PATHS,
  recording: RECORDING_PATHS,
  events: EVENTS_PATHS,
  storage: STORAGE_PATHS,
  retention: RETENTION_PATHS,
  cameras: CAMERAS_PATHS,
  notifications: NOTIFICATIONS_PATHS,
  time: TIME_PATHS,
  network: ['network.public_url'],
  system: [...UPDATES_PATHS, ...SYSTEM_PATHS, ...SESSION_PATHS],
  // The motion event sensitivity is listed with detection but drawn on Events.
  intelligence: [
    ...DETECTION_PATHS.filter((path) => !(EVENTS_PATHS as readonly string[]).includes(path)),
    MODEL_PATH,
    ...WEAK_PATHS,
    ...BUDGET_PATHS,
  ],
};
