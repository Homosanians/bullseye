import { Info, SlidersHorizontal, Video } from 'lucide-react';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import type { Device } from '../../api/types';
import { Collapsible } from '../../components/Collapsible';
import { SettingGroup, StackedRows } from '../../components/SettingRow';
import { SidePanel } from '../../components/SidePanel';
import { StreamTunePanel } from '../StreamTune';
import { ChoiceSetting, OnOffSetting } from './fields';
import { SaveBar, ScopeLoading, SectionForm } from './SectionForm';
import {
  LIVE_QUALITY_CHOICES,
  LIVE_QUALITY_INFO,
  RECORDING_PATHS,
  RecordingRows,
  RETENTION_PATHS,
  RetentionRows,
  TLS_TRUST_CHOICES,
  TLS_TRUST_INFO,
} from './sections';
import styles from './settings.module.css';
import { useSettingsScope, type SettingsScope } from './useSettingsScope';

/** Every setting a camera's Settings tab edits. */
export const CAMERA_PANEL_PATHS = [
  ...RECORDING_PATHS,
  ...RETENTION_PATHS,
  'analysis.face_recognition',
  'cameras.tls_trust',
  'liveview.quality',
] as const;

export type CameraPanelTab = 'overview' | 'settings' | 'streams';

export interface CameraPanelProps {
  device: Device;
  /** Camera names by id, for refusals that name another camera. */
  names: ReadonlyMap<string, string>;
  /** The global layer: what a camera inherits. */
  global: SettingsScope;
  /** Over the page (phones); docked beside it otherwise. */
  modal: boolean;
  onClose: () => void;
  /** After a save of the camera's settings (the panel announces it itself). */
  onSaved: () => void;
  /** Tells the page how many unsaved changes the panel holds (0 when it goes). */
  onDirty: (count: number) => void;
  /** The Overview tab: the camera's facts, and on Devices its picture and actions. */
  overview: ReactNode;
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
}: CameraPanelProps) {
  const api = useApi();
  const [tab, setTab] = useState<CameraPanelTab>('overview');
  // The panel says a save itself (on a phone the page behind it is inert, so the page toast would
  // not be read out). The time makes each save's text new, so a second save is announced too.
  const [savedText, setSavedText] = useState<string | null>(null);
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(device.id),
    update: (request) => api.updateCameraSettings(device.id, request),
    ownPaths: CAMERA_PANEL_PATHS,
    inheritedValue: (path) => {
      const value = global.stored(path);
      return value === undefined ? undefined : value.value;
    },
    onSaved: () => {
      setSavedText(
        `Saved for this camera at ${new Date().toLocaleTimeString('en-US', { timeStyle: 'medium' })}.`,
      );
      onSaved();
    },
  });
  const count = scope.changed().length;
  const report = useRef(onDirty);
  useEffect(() => {
    report.current = onDirty;
  });
  useEffect(() => {
    report.current(count);
  }, [count]);
  useEffect(
    () => () => {
      report.current(0);
    },
    [],
  );
  const overrides = CAMERA_PANEL_PATHS.filter(
    (path) => scope.stored(path)?.source === 'camera',
  ).length;

  return (
    <SidePanel
      title={device.name}
      mode={modal ? 'modal' : 'docked'}
      dirty={count > 0}
      onClose={onClose}
      scope="camera"
      tabs={[
        { value: 'overview', label: 'Overview', icon: Info },
        { value: 'settings', label: 'Settings', icon: SlidersHorizontal },
        { value: 'streams', label: 'Streams', icon: Video },
      ]}
      tab={tab}
      onTabChange={setTab}
      footer={
        tab === 'settings' && scope.settings ? (
          <SaveBar scope={scope} names={names} variant="panel" status={savedText} />
        ) : undefined
      }
    >
      {tab === 'overview' ? (
        overview
      ) : tab === 'streams' ? (
        // Its own Apply and Revert per stream: nothing here is part of the settings' save bar.
        <StreamTunePanel
          owner={{ device: device.id }}
          roles={['main', 'sub']}
          measured={device.streams}
        />
      ) : scope.settings === null ? (
        <ScopeLoading scope={scope} />
      ) : (
        <StackedRows value>
          <p className={styles.summary}>
            Rows without a note follow the global settings; {overrides === 0 ? 'none' : overrides}{' '}
            set for this camera.
          </p>
          <SectionForm scope={scope} name={`${device.name} settings`}>
            <div className={styles.panelForm}>
              <SettingGroup title="Retention" className={styles.panelSection}>
                <RetentionRows scope={scope} layer="camera" />
              </SettingGroup>
              <SettingGroup title="Recording" className={styles.panelSection}>
                <RecordingRows scope={scope} layer="camera" />
              </SettingGroup>
              <SettingGroup title="Live view" className={styles.panelSection}>
                <ChoiceSetting
                  scope={scope}
                  layer="camera"
                  path="liveview.quality"
                  label="Live quality"
                  info={LIVE_QUALITY_INFO}
                  choices={LIVE_QUALITY_CHOICES}
                />
              </SettingGroup>
              <div className={styles.panelSection}>
                <Collapsible
                  title="Advanced"
                  variant="card"
                  forceOpen={
                    scope.errors['analysis.face_recognition'] !== undefined ||
                    scope.errors['cameras.tls_trust'] !== undefined
                  }
                >
                  <OnOffSetting
                    scope={scope}
                    layer="camera"
                    path="analysis.face_recognition"
                    label="Face recognition"
                    look="checkbox"
                    checkboxLabel="Recognize faces on this camera"
                  />
                  <ChoiceSetting
                    scope={scope}
                    layer="camera"
                    path="cameras.tls_trust"
                    label="Certificate trust"
                    info={TLS_TRUST_INFO}
                    look="radios"
                    choices={TLS_TRUST_CHOICES}
                  />
                </Collapsible>
              </div>
            </div>
          </SectionForm>
        </StackedRows>
      )}
    </SidePanel>
  );
}
