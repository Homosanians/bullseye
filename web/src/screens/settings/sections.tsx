import { JurisdictionSetting } from './JurisdictionSetting';
import { useTranslation } from 'react-i18next';
import { useEffect, useMemo, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import inputStyles from '../../components/TextInput.module.css';
import type { Health, HealthAlert, RetentionStrategy } from '../../api/types';
import { Callout } from '../../components/Callout';
import { CellStack } from '../../components/CellStack';
import { Collapsible } from '../../components/Collapsible';
import { NumberField } from '../../components/NumberField';
import { areaHref } from '../areas';
import { SettingGroup, SettingNote, SettingRow } from '../../components/SettingRow';
import { Severity } from '../../components/Severity';
import { Switch } from '../../components/Switch';
import { Table, type TableColumn } from '../../components/Table';
import { formatLastEvent } from '../format';
import {
  EVENT_TYPES_TIP,
  EventTypeSettings,
  MOTION_EVENT_SENSITIVITY_LABEL,
} from './EventKindSettings';
import { AutomaticRetentionRows, SpaceSplit, useCameraOverrides } from './RetentionAutomatic';
import { EVENT_FOOTAGE_PATHS, useHealth } from './RetentionEvents';
import { KeptFootage } from './RetentionKept';
import { CAP_PATHS, CELL_KEYS, strategyText } from './retentionGrid';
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
} from './retentionText';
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

/** A whole number of days with its noun: "1 day", "41 days". */
export const daysOf = (days: number) => `${days} ${days === 1 ? 'day' : 'days'}`;

export interface SectionProps {
  scope: SettingsScope;
}

/** Whether any of these settings is refused: its collapsed section then opens. */
export const refused = (scope: SettingsScope, paths: readonly string[]) =>
  paths.some((path) => scope.errors[path] !== undefined);

/** Whether one of these settings' rows is asked to take the focus (a search result's jump). */
export const asked = (scope: SettingsScope, paths: readonly string[]) =>
  scope.focusRequest !== null && paths.includes(scope.focusRequest);

export interface AdvancedProps extends SectionProps {
  /** Opens at first, as in search results; it can still be closed. */
  open?: boolean;
}

/** The days the fixed days keep everything for, as the page shows them now. */
export function days(scope: SettingsScope): number {
  const total = current(scope, 'retention.total_days');
  return typeof total === 'number' ? total : 30;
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
 * The video's retention the audio's may not pass: the total days under fixed days, the age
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

/** Whose timestamps a camera's footage gets. A camera can set its own. */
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
 * Events page, a link under the table.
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

/**
 * What a camera overrides of its retention (the strategy itself is global), under either strategy: the grid's day
 * settings and caps, the split, its own age limit, and its event footage.
 */
export const CAMERA_RETENTION_PATHS = [
  ...FIXED_DAYS_PATHS,
  ...CELL_KEYS.map((key) => CAP_PATHS[key]),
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
 * Retention rows of a camera's panel: the strategy as text, then the rows that apply under it.
 * Under the automatic strategy the grid, its Space split and the camera's own age limit; under the fixed days the grid.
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
  return (
    <>
      {layer === 'camera' && <SettingNote>{strategyText(strategy)}</SettingNote>}
      {strategy === 'space' ? (
        <AutomaticRetentionRows scope={scope} layer={layer} cameraId={cameraId} />
      ) : (
        <FixedDaysRows scope={scope} layer={layer} cameraId={cameraId} />
      )}
    </>
  );
}

/** The fixed days: the grid holds the days, and the event share has its Space split while events use it. */
export function FixedDaysRows({
  scope,
  layer,
  health,
  cameraId,
}: {
  scope: SettingsScope;
  layer: Layer;
  /** The global page's health, for the estimates; read by the grid otherwise. */
  health?: Health | null;
  cameraId?: string;
}) {
  const global = layer === 'global';
  // The global page works each camera out on its own (its own settings), as Automatic does: one read of the health.
  const read = useHealth(global ? health : null);
  const ids = useMemo(() => {
    const storage = read?.storage;
    if (!storage) return [];
    const gone = new Set(storage.deletedCameras.map((camera) => camera.cameraId));
    return [...new Set(storage.streams.map((stream) => stream.cameraId))]
      .filter((id) => !gone.has(id))
      .sort();
  }, [read]);
  const { own } = useCameraOverrides(global ? ids : [], scope.savedCount);
  return (
    <>
      <KeptFootage
        scope={scope}
        layer={layer}
        strategy="days"
        health={global ? read : undefined}
        cameraId={cameraId}
        {...(global ? { cameraOwn: own } : {})}
      />
      <SpaceSplit scope={scope} layer={layer} strategy="days" />
    </>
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

export function GeneralSection({ scope }: SectionProps) {
  // Only what changes Bullseye for everyone, an admin's: the theme and Talk
  // follow one person and are in Preferences.
  return (
    <SectionForm scope={scope} name="General">
      <LiveViewCard scope={scope} />
      <GeneralPrivacyCard scope={scope} />
      <ModuleSettings target="general" scope={scope} />
    </SectionForm>
  );
}

/** Which stream the live view plays. A camera can set its own. */
export const LIVE_QUALITY_CHOICES = [
  { value: 'auto', label: 'Auto' },
  { value: 'high', label: 'High' },
  { value: 'low', label: 'Low' },
];

export const LIVE_QUALITY_INFO =
  'Which stream the live view plays. Auto: the sub stream in the grid and the main stream in the large view. High: the main stream everywhere, the grid included; many cameras at once may be more than the browser can decode. Low: the sub stream everywhere, the large view included; the LQ and HQ buttons still switch for the moment. Thumbnails beside the large view always play the sub stream. A camera with one stream plays what it has.';

export const SEAMLESS_TILES_INFO =
  'The live grid has no gaps, rounded corners or padding: the pictures touch, like a video wall. Names and states still sit over each picture.';

/**
 * Settings › General › Live view: how the live grid looks and which stream it plays, for everyone.
 * Its one caption says so: every card in Settings is server-wide, this one sits beside a person's
 * own Live view rows (Preferences › This device), so it says it.
 */
export function LiveViewCard({ scope }: SectionProps) {
  return (
    <SettingGroup title="Live view" description="Applies to everyone on this server">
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
        label="Dim while catching up"
        info={DIM_INFO}
      />
      <OnOffSetting
        scope={scope}
        layer="global"
        path="liveview.thumbnails_follow_playback"
        label="Thumbnails follow playback"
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

export function GeneralPrivacyCard({ scope }: SectionProps) {
  return (
    <SettingGroup variant="plain">
      <JurisdictionSetting scope={scope} />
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
  const { t } = useTranslation('core');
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
        add={t('rankedList.addCodec')}
      />
      <RankedListSetting
        scope={scope}
        layer={layer}
        path={AUDIO_CODEC_PATH}
        label="Audio codecs"
        info={WANTED_AUDIO_INFO}
        choices={AUDIO_CODECS}
        empty={WANTED_EMPTY}
        add={t('rankedList.addCodec')}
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
  'A PTZ camera goes back to its home position after this many seconds without anyone controlling it. 0 means never, except that a camera that can’t say where it points still counts as home after 5 minutes. It gives way to anyone who takes control.';

/** The same row for a camera with no way home: it goes home by itself, and Bullseye only counts it home. */
export const RETURN_HOME_OWN_INFO =
  'This camera goes home by itself, as set up in its own app; Bullseye sends it nothing. After this many seconds with no move, Bullseye counts it home and its zones apply again, so set the same time as the camera’s own return. 0 means never for a camera that knows where it points; this one can’t say, so at 0 Bullseye still counts it home after 5 minutes with no move.';

/**
 * Whether the camera's Return home after idle is set (above 0), as shown, edits included. For a camera with no way home it is what counts the camera
 * home after a move: at 0 it is still counted home after 5 minutes (`PtzIdleHome`), its zones paused until then.
 */
export function idleTimeSet(scope: SettingsScope): boolean {
  const seconds = current(scope, 'ptz.return_home_after');
  return typeof seconds === 'number' && seconds > 0;
}

/** The return-home row: one global value, which a camera can override. */
export function ReturnHomeSetting({
  scope,
  layer,
  info = RETURN_HOME_INFO,
}: SectionProps & { layer: Layer; info?: string }) {
  return (
    <DurationSetting
      scope={scope}
      layer={layer}
      path="ptz.return_home_after"
      label="Return home after idle"
      info={info}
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
          (calibrate is no use to the other modes). */}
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
 * The axis switches of a PTZ card, last in it under a closed Advanced (they are not for every
 * setup), globally and on a camera alike. It opens for a refused one or a jump to one; `open` opens it at first.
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
      {
        key: 'message',
        header: 'Alert',
        // A sentence to act on: read whole, on as many lines as it takes, beside its severity on a phone.
        minWidth: 180,
        render: (alert) => <CellStack value={alert.message} whole />,
      },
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
const API_WHERE = { where: 'API', href: `${areaHref('settings')}/api` };
const SYSTEM_WHERE = { where: 'System', href: `${areaHref('settings')}/system` };
/** A place on Settings › Intelligence: the page's name, the link to the tab that draws the row. */
const intelligenceWhere = (tab: string) => ({
  where: 'Intelligence',
  href: `${areaHref('settings')}/intelligence/${tab}`,
});
const INTELLIGENCE_WHERE = intelligenceWhere('detection');
const MODELS_WHERE = intelligenceWhere('models');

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
  'retention.high_quality_share': { label: 'HQ split', ...RETENTION_WHERE },
  'retention.camera_sharing': { label: 'Cameras', ...RETENTION_WHERE },
  'retention.quality_split': { label: 'HQ split', ...RETENTION_WHERE },
  'retention.max_days': { label: 'Age limit', ...RETENTION_WHERE },
  // The grid's settings: one place, Kept footage, whose cell each refusal or link then focuses.
  ...Object.fromEntries(
    [
      'retention.total_days',
      'retention.tiered',
      'retention.high_quality_days',
      'retention.event_mode',
      'retention.event_hq_days',
      'retention.event_lq_days',
      'retention.event_quality',
      ...CELL_KEYS.map((key) => CAP_PATHS[key]),
    ].map((path) => [path, { label: english.core.retentionGrid.label, ...RETENTION_WHERE }]),
  ),
  'retention.event_space_percent': { label: 'Events share', ...RETENTION_WHERE },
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
  'liveview.dim_when_catching_up': { label: 'Dim while catching up', ...GENERAL_WHERE },
  'liveview.thumbnails_follow_playback': {
    label: 'Thumbnails follow playback',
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
  'api.requests_per_minute': { label: english.core.accessTokens.requests, ...API_WHERE },
  'api.images_at_once': { label: english.core.accessTokens.pictures, ...API_WHERE },
  'api.streams_per_token': { label: english.core.accessTokens.streams, ...API_WHERE },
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
};

/** What an access token may ask for (global only). */
export const API_PATHS = [
  'api.requests_per_minute',
  'api.images_at_once',
  'api.streams_per_token',
] as const;

/**
 * Settings › API's Advanced: what an access token may ask for. Drawn at once, beside the tokens whose code comes later, so that a
 * search that leads to one of these rows finds it there.
 */
export function ApiLimitsCard({ scope, open = false }: AdvancedProps) {
  const { t } = useTranslation('core');
  return (
    <Collapsible
      title={t('accessTokens.advanced')}
      variant="card"
      defaultOpen={open}
      forceOpen={refused(scope, API_PATHS) || asked(scope, API_PATHS)}
    >
      <NumberSetting
        scope={scope}
        layer="global"
        path="api.requests_per_minute"
        label={t('accessTokens.requests')}
        info={t('accessTokens.requestsInfo')}
        unit={t('accessTokens.requestsUnit')}
        min={10}
        max={6000}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="api.images_at_once"
        label={t('accessTokens.pictures')}
        info={t('accessTokens.picturesInfo')}
        unit={t('accessTokens.picturesUnit')}
        min={1}
        max={8}
      />
      <NumberSetting
        scope={scope}
        layer="global"
        path="api.streams_per_token"
        label={t('accessTokens.streams')}
        info={t('accessTokens.streamsInfo')}
        unit={t('accessTokens.streamsUnit')}
        min={1}
        max={32}
      />
    </Collapsible>
  );
}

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
  api: API_PATHS,
  network: ['network.public_url'],
  system: [...UPDATES_PATHS, ...SYSTEM_PATHS, ...SESSION_PATHS],
  // The motion event sensitivity is listed with detection but drawn on Events.
  intelligence: [
    ...DETECTION_PATHS.filter((path) => !(EVENTS_PATHS as readonly string[]).includes(path)),
    MODEL_PATH,
    ...WEAK_PATHS,
  ],
};
