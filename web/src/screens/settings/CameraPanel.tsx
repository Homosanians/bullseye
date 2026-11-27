import { Bell, Info, Shapes, SlidersHorizontal, Video } from 'lucide-react';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { Device, ModuleInfo } from '../../api/types';
import { cameraContributedPaths } from '../../modules/contributions';
import { ModuleSettings } from '../../modules/ModuleSettings';
import { DETECTION, detectionShown } from '../../modules/detection/detection';
import { useModules } from '../../modules/useModules';
import { filtersLeftWithoutZone, useZoneDraft } from '../zones/zoneDraft';
import { ZoneEditor } from '../zones/ZoneEditor';
import { Button } from '../../components/Button';
import { Collapsible } from '../../components/Collapsible';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { InfoTip } from '../../components/InfoTip';
import { SettingGroup, SettingNote } from '../../components/SettingRow';
import { SidePanel } from '../../components/SidePanel';
import { formatClock } from '../../time/boxTime';
import { CameraSettingsContext } from '../devices/CameraClockCard';
import { FIT_CHOICES, FIT_INFO } from '../liveOptions';
import { StreamTunePanel } from '../StreamTune';
import { SERVER_MOTION_PATH, eventRecordDefault } from '../../api/eventRecordPaths';
import { settingDefault } from '../../api/settingDefaults';
import { DetectionRows, DETECTION_PATHS, useDetectionGroupDrawn } from './DetectionSettings';
import { EVENT_TYPES_TIP, EventTypeSettings, eventRecordPaths } from './EventKindSettings';
import { CameraNotifications } from './CameraNotifications';
import { PtzSettings } from './PtzSettings';
import { AUTOTRACK_CAMERA_PATHS } from './AutotrackSettings';
import { ChoiceSetting } from './fields';
import { HourlyBudgetSetting } from './ModulesBudget';
import { SaveBar, ScopeLoading, SectionForm, type StagedEdit } from './SectionForm';
import {
  CAMERA_RETENTION_PATHS,
  FIXED_DAYS_PATHS,
  LIVE_QUALITY_CHOICES,
  LIVE_QUALITY_INFO,
  RECORDING_PATHS,
  RecordingRows,
  RetentionRows,
  TIMESTAMPS_CHOICES,
  TIMESTAMPS_INFO,
  TLS_TRUST_CHOICES,
  TLS_TRUST_INFO,
  WantedCameraRows,
} from './sections';
import styles from './settings.module.css';
import { useSettingsScope, type SettingsScope } from './useSettingsScope';
import { AUDIO_CODEC_PATH, VIDEO_CODEC_PATH } from '../../api/wantedCodecs';
import { WANTED_CAMERA_SETTINGS_INFO } from './wantedText';

/** A saved list setting of the camera (what the server acts on), empty when it is not a list. */
const savedList = (scope: SettingsScope, path: string): readonly string[] => {
  const value = scope.stored(path)?.value;
  return Array.isArray(value) ? value.map(String) : [];
};

/** Every setting a camera's panel edits: its Settings tab, and the wanted camera settings on Streams. */
export const CAMERA_PANEL_PATHS = [
  VIDEO_CODEC_PATH,
  AUDIO_CODEC_PATH,
  ...RECORDING_PATHS,
  // The Events group; the motion event sensitivity comes with DETECTION_PATHS.
  'events.record.*',
  ...CAMERA_RETENTION_PATHS,
  'cameras.tls_trust',
  'liveview.quality',
  'ptz.enabled',
  'ptz.return_home_after',
  'ptz.swap_axes',
  'ptz.invert_pan',
  'ptz.invert_tilt',
  'ptz.pad',
  'ptz.button_speed',
  'ptz.move_mode',
  'ptz.view_pan_share',
  'ptz.view_tilt_share',
  // Autotrack (1k); its zoom comes with Task 12.
  ...AUTOTRACK_CAMERA_PATHS,
  'liveview.fit',
  'clock.sync',
  ...DETECTION_PATHS,
  'notifications.break_time',
  // A camera's own share of the analysis budget (1f D6), drawn while a module of footage is on.
  'analysis.tier2_hourly_seconds',
] as const;

export type CameraPanelTab = 'overview' | 'settings' | 'streams' | 'zones' | 'notifications';

/**
 * Whether a module of recorded footage (any but detection) is on for a camera: it lists the camera
 * among those it is on for, or its switch is global only and on, which is on for every camera.
 */
export function footageOn(modules: readonly ModuleInfo[], cameraId: string): boolean {
  return modules.some(
    (module) =>
      module.id !== DETECTION &&
      module.state !== 'unavailable' &&
      (module.onCameras.includes(cameraId) ||
        (module.on && !module.switchScopes.includes('camera'))),
  );
}

/** The camera's detection settings; the row about a PTZ camera away from home only for a PTZ camera. */
function DetectionGroup({ deviceId, scope }: { deviceId: string; scope: SettingsScope }) {
  const api = useApi();
  const drawn = useDetectionGroupDrawn('camera.detection');
  // A module of recorded footage on for this camera: its own hourly budget (1f D6).
  const footage = footageOn(useModules(), deviceId);
  const [ptz, setPtz] = useState(false);
  useEffect(() => {
    let current = true;
    api.getPtzCapabilities(deviceId).then(
      (caps) => {
        if (current) setPtz(caps.hasPtz);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, deviceId]);
  if (!drawn) return null;
  return (
    <SettingGroup title="Detection">
      <DetectionRows scope={scope} layer="camera" ptz={ptz} />
      <ModuleSettings target="camera.detection" scope={scope} camera={deviceId} />
      {footage && <HourlyBudgetSetting scope={scope} layer="camera" />}
    </SettingGroup>
  );
}

/** Whether a module's block holds a row of these: the elements after its subheading, to the next one. */
function blockHolds(block: Element, isOwn: (path: string) => boolean): boolean {
  for (let next = block.nextElementSibling; next; next = next.nextElementSibling) {
    if (next.hasAttribute('data-subheading')) return false;
    const rows = [next, ...Array.from(next.querySelectorAll('[data-setting-row]'))];
    if (
      rows.some((row) => {
        const path = row.getAttribute('data-setting-row');
        return path !== null && isOwn(path);
      })
    ) {
      return true;
    }
  }
  return false;
}

/**
 * Once the Settings tab is drawn with the modules read (`ready`): scrolls to the block of `module`
 * (`data-module-block`) and focuses its heading. A module with blocks in several groups lands on the
 * first that holds a value of this camera's own (`isOwn`), else on the first in order. A module not
 * on for the camera has no block, and the tab stays at its top: Cameras that differ sends such a
 * camera to its tab's Cameras card instead. Once only: later renders leave the scroll alone.
 */
function useLandOnBlock(
  module: string | undefined,
  ready: boolean,
  isOwn: (path: string) => boolean,
) {
  const landed = useRef(module === undefined);
  useEffect(() => {
    if (landed.current || !ready || module === undefined) return;
    landed.current = true;
    const panel = document.querySelector('[data-scope="camera"]');
    if (!panel) return;
    const blocks = Array.from(
      panel.querySelectorAll(`[data-module-block="${CSS.escape(module)}"]`),
    );
    const block = blocks.find((candidate) => blockHolds(candidate, isOwn)) ?? blocks[0];
    const heading = block?.querySelector('h3');
    if (!heading) return;
    if (!heading.hasAttribute('tabindex')) heading.setAttribute('tabindex', '-1');
    // jsdom has no scrollIntoView.
    if (typeof heading.scrollIntoView === 'function') heading.scrollIntoView({ block: 'start' });
    heading.focus({ preventScroll: true });
  });
}
export interface CameraPanelProps {
  device: Device;
  /** Camera names by id, for refusals that name another camera. */
  names: ReadonlyMap<string, string>;
  /** The global layer: what a camera inherits. */
  global: SettingsScope;
  /** Over the page (below 1230 px, `usePanelDocks`); docked beside it otherwise. */
  modal: boolean;
  onClose: () => void;
  /** After a save of the camera's settings (the panel announces it itself). */
  onSaved: () => void;
  /** Tells the page how many unsaved changes the panel holds (0 when it goes). */
  onDirty: (count: number) => void;
  /** The Overview tab: the camera's facts, and on Devices its picture and actions. */
  overview: ReactNode;
  /** The tab it opens on: Overview unless a link asks for another (the Intelligence page's advice opens Streams). */
  initialTab?: CameraPanelTab;
  /** The open tab, when the page holds it (the camera view keeps it in its address). */
  tab?: CameraPanelTab;
  onTabChange?: (tab: CameraPanelTab) => void;
  /** Rising from the bottom edge, the page above it usable (`SidePanel` `sheet`): a phone's camera view. */
  sheet?: boolean;
  /**
   * A module whose block a link asked for (a module tab's Cameras that differ): the Settings tab is
   * scrolled to it once, its heading focused.
   */
  module?: string;
}

/**
 * One camera's side panel: Overview (what the page gives) and Settings, the camera's overrides of
 * the global settings with its own save bar. Settings › Cameras and Devices both open this one,
 * so a camera's settings have one implementation. The panel's settings state lives as long as the
 * panel (switching tabs keeps the edits); give it `key={device.id}` so another camera starts clean.
 */
export function CameraPanel({
  device,
  names,
  global,
  modal,
  onClose,
  onSaved,
  onDirty,
  overview,
  initialTab = 'overview',
  tab: heldTab,
  onTabChange,
  sheet = false,
  module,
}: CameraPanelProps) {
  const api = useApi();
  const { t } = useTranslation('core');
  const [ownTab, setOwnTab] = useState<CameraPanelTab>(initialTab);
  const tab = heldTab ?? ownTab;
  const setTab = (next: CameraPanelTab) => {
    setOwnTab(next);
    onTabChange?.(next);
  };
  // Its own rows and what the modules that are on contribute to its groups.
  const modules = useModules();
  const panelPaths = [...CAMERA_PANEL_PATHS, ...cameraContributedPaths(modules)];
  // The panel says a save itself (over the page, the page behind it is inert, so the page toast
  // would not be read out). The time makes each save's text new, so a second save is announced too.
  const [savedText, setSavedText] = useState<string | null>(null);
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(device.id),
    update: (request) => api.updateCameraSettings(device.id, request),
    ownPaths: panelPaths,
    inheritedValue: (path) => {
      const value = global.stored(path);
      // Bullseye's motion that the global layer does not set follows this camera's own detector.
      if (path === SERVER_MOTION_PATH && value?.source !== 'global') {
        return eventRecordDefault(path);
      }
      // A kind the global layer does not list yet is recorded there: the built-in default.
      return value === undefined ? settingDefault(path) : value.value;
    },
    inheritedSettled: (path) => global.draft[path] === undefined,
    onSaved: () => {
      setSavedText(`Saved for this camera at ${formatClock(new Date(), { seconds: true })}.`);
      onSaved();
    },
  });
  // The strategy is the box's: a camera follows it, and shows the rows that apply under it.
  const strategy = global.stored('retention.strategy')?.value === 'days' ? 'days' : 'space';
  // The box's segment length (a global setting): how long a picture taken at home can take.
  const segment =
    global.stored('recording.segment_length')?.value ?? settingDefault('recording.segment_length');
  const segmentSeconds = typeof segment === 'number' && segment > 0 ? segment : 60;
  const count = scope.changed().length;
  // The zones, held here so their edits outlive a change of tab; only an editor gets the tab, and
  // only while detection is on for some camera (Q8): the zones are kept while it is off.
  const editsZones = usePermissions().has('editDeviceSettings') && detectionShown(modules);
  const zones = useZoneDraft(device.id);
  const unsaved = count + (zones.changed ? 1 : 0);
  // The zone list is a staged change of the panel's save bar, saved before the settings: a
  // refused list keeps the settings staged and opens the tab where its fields are.
  // A save that removes a zone filters use, or makes it a mask, asks first: they will match nothing
  // through it (the save changes no filter).
  const [leaving, setLeaving] = useState<{ count: number; answer: (go: boolean) => void } | null>(
    null,
  );
  const saveZones = () =>
    zones.save().then((kept) => {
      if (kept)
        setSavedText(`Saved for this camera at ${formatClock(new Date(), { seconds: true })}.`);
      else setTab('zones');
      return kept;
    });
  const zoneEdit: StagedEdit = {
    changed: zones.changed,
    pending: zones.pending,
    save: () => {
      const left = filtersLeftWithoutZone(zones.saved, zones.zones);
      if (left.length === 0) return saveZones();
      return new Promise<boolean>((resolve) => {
        setLeaving({ count: left.length, answer: resolve });
      }).then((go) => {
        setLeaving(null);
        if (go) return saveZones();
        setTab('zones');
        return false;
      });
    },
    discard: zones.cancel,
  };
  const report = useRef(onDirty);
  useEffect(() => {
    report.current = onDirty;
  });
  useEffect(() => {
    report.current(unsaved);
  }, [unsaved]);
  useEffect(
    () => () => {
      report.current(0);
    },
    [],
  );
  // Only the overrides that apply under the box's strategy are counted and shown; the others stay stored, and can be reset.
  // The event footage settings apply under both, so they are never hidden.
  const hiddenPaths: readonly string[] =
    strategy === 'space'
      ? FIXED_DAYS_PATHS
      : ['retention.high_quality_share', 'retention.quality_split', 'retention.max_days'];
  const isOwn = (path: string) => scope.stored(path)?.source === 'camera';
  useLandOnBlock(
    module,
    tab === 'settings' && scope.settings !== null && modules.length > 0,
    isOwn,
  );
  const hidden = hiddenPaths.filter(isOwn);
  const overrides =
    panelPaths.filter((path) => isOwn(path) && !hiddenPaths.includes(path)).length +
    eventRecordPaths(scope).filter(isOwn).length;

  return (
    <SidePanel
      title={device.name}
      mode={sheet ? 'sheet' : modal ? 'modal' : 'docked'}
      dirty={unsaved > 0}
      onClose={onClose}
      scope="camera"
      size="camera"
      tabs={[
        { value: 'overview', label: 'Overview', icon: Info },
        { value: 'settings', label: 'Settings', icon: SlidersHorizontal },
        { value: 'streams', label: 'Streams', icon: Video },
        ...(editsZones ? [{ value: 'zones' as const, label: 'Zones', icon: Shapes }] : []),
        { value: 'notifications', label: t('cameraNotifications.tab'), icon: Bell },
      ]}
      tab={tab}
      onTabChange={setTab}
      footer={
        (scope.settings || zones.changed) &&
        (tab !== 'overview' || unsaved > 0 || savedText !== null) ? (
          <SaveBar
            scope={scope}
            names={names}
            variant="panel"
            status={savedText}
            edits={editsZones ? [zoneEdit] : []}
            rows={tab !== 'overview'}
          />
        ) : undefined
      }
    >
      {tab === 'overview' ? (
        <CameraSettingsContext value={scope.settings ? scope : null}>
          {overview}
        </CameraSettingsContext>
      ) : tab === 'streams' ? (
        // Its own Apply and Revert per stream; the wanted camera settings under them are settings,
        // saved with the panel's save bar.
        <StreamTunePanel
          owner={{ device: device.id }}
          roles={['main', 'sub']}
          measured={device.streams}
          {...(scope.settings
            ? {
                wanted: {
                  video: savedList(scope, VIDEO_CODEC_PATH),
                  audio: savedList(scope, AUDIO_CODEC_PATH),
                },
              }
            : {})}
        >
          {scope.settings === null ? (
            <ScopeLoading scope={scope} />
          ) : (
            <SectionForm scope={scope} name={`${device.name} wanted camera settings`} savesWithBar>
              <SettingGroup title="Wanted camera settings" info={WANTED_CAMERA_SETTINGS_INFO}>
                <WantedCameraRows scope={scope} layer="camera" />
              </SettingGroup>
            </SectionForm>
          )}
        </StreamTunePanel>
      ) : tab === 'zones' && editsZones ? (
        <ZoneEditor device={device} draft={zones} scope={scope} segmentSeconds={segmentSeconds} />
      ) : tab === 'notifications' ? (
        // The camera's break between pushes lives here, saved with the panel's save bar, over
        // what can notify me about the camera.
        <CameraNotifications device={device} scope={scope} />
      ) : scope.settings === null ? (
        <ScopeLoading scope={scope} />
      ) : (
        <div className={styles.stack}>
          <SettingNote>
            {overrides === 0 ? 'None' : overrides} set for this camera.{' '}
            <InfoTip about="Set for this camera" placement="bottom" align="start">
              A dot marks a value set for this camera; the rest follow the global settings.
            </InfoTip>
          </SettingNote>
          {hidden.length > 0 && (
            <SettingNote>
              {hidden.length} {strategy === 'space' ? 'fixed-days' : 'automatic retention'} override
              {hidden.length === 1 ? '' : 's'} not used now.{' '}
              <Button
                variant="link"
                onClick={() => {
                  for (const path of hidden) scope.reset(path);
                }}
              >
                {strategy === 'space' ? 'Reset day overrides' : 'Reset automatic overrides'}
              </Button>
            </SettingNote>
          )}
          <SectionForm scope={scope} name={`${device.name} settings`} savesWithBar>
            <div className={styles.panelForm}>
              <SettingGroup title="Retention">
                <RetentionRows
                  scope={scope}
                  layer="camera"
                  strategy={strategy}
                  cameraId={device.id}
                />
              </SettingGroup>
              <SettingGroup title="Recording">
                <RecordingRows scope={scope} layer="camera" strategy={strategy} />
              </SettingGroup>
              <SettingGroup title="Events" info={EVENT_TYPES_TIP}>
                <EventTypeSettings scope={scope} layer="camera" cameraId={device.id} />
                <ModuleSettings target="camera.events" scope={scope} camera={device.id} />
              </SettingGroup>
              <DetectionGroup deviceId={device.id} scope={scope} />
              <SettingGroup title="Live view">
                <ChoiceSetting
                  scope={scope}
                  layer="camera"
                  path="liveview.quality"
                  label="Live quality"
                  info={LIVE_QUALITY_INFO}
                  choices={LIVE_QUALITY_CHOICES}
                />
                <ChoiceSetting
                  scope={scope}
                  layer="camera"
                  path="liveview.fit"
                  label="Picture"
                  info={FIT_INFO}
                  choices={FIT_CHOICES}
                />
              </SettingGroup>
              <PtzSettings deviceId={device.id} scope={scope} />
              <Collapsible
                title="Advanced"
                variant="card"
                forceOpen={
                  scope.errors['cameras.tls_trust'] !== undefined ||
                  scope.errors['cameras.timestamps'] !== undefined
                }
              >
                <ChoiceSetting
                  scope={scope}
                  layer="camera"
                  path="cameras.tls_trust"
                  label="Certificate trust"
                  info={TLS_TRUST_INFO}
                  look="radios"
                  choices={TLS_TRUST_CHOICES}
                />
                <ChoiceSetting
                  scope={scope}
                  layer="camera"
                  path="cameras.timestamps"
                  label="Camera clock"
                  info={TIMESTAMPS_INFO}
                  choices={TIMESTAMPS_CHOICES}
                />
              </Collapsible>
            </div>
          </SectionForm>
        </div>
      )}
      {leaving !== null && (
        <ConfirmDialog
          title={t('zones.leftTitle')}
          confirmLabel={t('zones.leftConfirm')}
          cancelLabel={t('zones.leftCancel')}
          onConfirm={() => {
            leaving.answer(true);
          }}
          onCancel={() => {
            leaving.answer(false);
          }}
        >
          {t('zones.leftBody', { count: leaving.count })}
        </ConfirmDialog>
      )}
    </SidePanel>
  );
}
