import { BellRing, Cctv, Info, SlidersHorizontal, Webcam, type LucideIcon } from 'lucide-react';
import { useId, useState } from 'react';
import { useApi } from '../../api/context';
import type { Device, DeviceKind, DeviceStatus } from '../../api/types';
import { ActionLinks, StatusText, type StatusWordTone } from '../../components/ActionLinks';
import { Collapsible } from '../../components/Collapsible';
import { Icon } from '../../components/Icon';
import { SettingGroup, StackedRows } from '../../components/SettingRow';
import { KeyValueList, SidePanel } from '../../components/SidePanel';
import { Status } from '../../components/Status';
import { StatusDot, type StatusTone } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { areaHref } from '../areas';
import { RECORDING_MODE_LABEL, STATUS_LABEL } from '../format';
import { OnOffSetting } from './fields';
import { SaveButtons, ScopeLoading, SectionForm } from './SectionForm';
import { RECORDING_PATHS, RecordingRows, RETENTION_PATHS, RetentionRows } from './sections';
import styles from './settings.module.css';
import { useSettingsScope } from './useSettingsScope';

const KIND: Record<DeviceKind, { icon: LucideIcon; label: string }> = {
  camera: { icon: Cctv, label: 'Camera' },
  bullet: { icon: Cctv, label: 'Bullet camera' },
  dome: { icon: Webcam, label: 'Dome camera' },
  turret: { icon: Webcam, label: 'Turret camera' },
  doorbell: { icon: BellRing, label: 'Doorbell' },
};

const DOT: Record<DeviceStatus, StatusTone> = {
  online: 'success',
  connecting: 'warning',
  offline: 'danger',
};

const WORD: Record<DeviceStatus, StatusWordTone> = {
  online: 'success',
  connecting: 'warning',
  offline: 'danger',
};

export const cameraHref = (id?: string) =>
  `${areaHref('settings')}/cameras${id ? `/${encodeURIComponent(id)}` : ''}`;

const COLUMNS: readonly TableColumn<Device>[] = [
  {
    key: 'dot',
    header: 'State',
    hideHeader: true,
    kind: 'dot',
    width: 24,
    render: (device) => <StatusDot tone={DOT[device.status]} />,
  },
  {
    key: 'type',
    header: 'Type',
    kind: 'type',
    width: 56,
    render: (device) => (
      <>
        <Icon icon={KIND[device.kind].icon} />
        <span className="sr-only">{KIND[device.kind].label}</span>
      </>
    ),
  },
  { key: 'name', header: 'Name', render: (device) => device.name },
  {
    key: 'status',
    header: 'Status',
    width: 120,
    render: (device) => (
      <StatusText tone={WORD[device.status]}>{STATUS_LABEL[device.status]}</StatusText>
    ),
  },
  { key: 'model', header: 'Model', width: 160, render: (device) => device.model },
  { key: 'address', header: 'Address', width: 150, render: (device) => device.address },
  {
    key: 'mode',
    header: 'Recording',
    width: 120,
    render: (device) => RECORDING_MODE_LABEL[device.recordingMode],
  },
];

const PANEL_PATHS = [...RECORDING_PATHS, ...RETENTION_PATHS, 'analysis.face_recognition'] as const;

type PanelTab = 'overview' | 'settings';

/** One camera's panel: the facts, and its overrides of the global settings. */
function CameraPanel({
  device,
  names,
  onClose,
  onSaved,
}: {
  device: Device;
  names: ReadonlyMap<string, string>;
  onClose: () => void;
  onSaved: () => void;
}) {
  const api = useApi();
  const [tab, setTab] = useState<PanelTab>('settings');
  const formId = useId();
  // The page behind the panel is inert, so its toast is not read out: the panel says it itself.
  // The time makes each save's text new, so a second save is announced too.
  const [savedText, setSavedText] = useState<string | null>(null);
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(device.id),
    update: (request) => api.updateCameraSettings(device.id, request),
    onSaved: () => {
      setSavedText(
        `Saved for this camera at ${new Date().toLocaleTimeString('en-US', { timeStyle: 'medium' })}.`,
      );
      onSaved();
    },
  });
  const main = device.streams.find((stream) => stream.role === 'main');

  return (
    <SidePanel
      title={device.name}
      onClose={onClose}
      tabs={[
        { value: 'overview', label: 'Overview', icon: Info },
        { value: 'settings', label: 'Settings', icon: SlidersHorizontal },
      ]}
      tab={tab}
      onTabChange={setTab}
      footer={
        tab === 'settings' && scope.settings ? (
          <>
            <Status className={styles.panelStatus}>{savedText}</Status>
            <SaveButtons scope={scope} paths={PANEL_PATHS} form={formId} />
          </>
        ) : undefined
      }
    >
      {tab === 'overview' ? (
        <KeyValueList
          items={[
            {
              key: 'status',
              label: 'Status',
              value: (
                <StatusText tone={WORD[device.status]}>{STATUS_LABEL[device.status]}</StatusText>
              ),
            },
            { key: 'model', label: 'Model', value: device.model },
            { key: 'address', label: 'Address', value: device.address },
            {
              key: 'mode',
              label: 'Recording',
              value: RECORDING_MODE_LABEL[device.recordingMode],
            },
            {
              key: 'main',
              label: 'Main stream',
              value:
                main?.width && main.height
                  ? `${main.width}×${main.height}${main.frameRate ? `, ${main.frameRate} fps` : ''}`
                  : 'Not measured yet',
            },
          ]}
        />
      ) : scope.settings === null ? (
        <ScopeLoading scope={scope} />
      ) : (
        <StackedRows value>
          <SectionForm
            id={formId}
            scope={scope}
            name={`${device.name} settings`}
            paths={PANEL_PATHS}
            names={names}
            actions="none"
          >
            <div className={styles.panelForm}>
              <SettingGroup title="Retention" className={styles.panelSection}>
                <RetentionRows scope={scope} layer="camera" />
              </SettingGroup>
              <SettingGroup title="Recording" className={styles.panelSection}>
                <RecordingRows scope={scope} layer="camera" />
              </SettingGroup>
              <div className={styles.panelSection}>
                <Collapsible title="Advanced" variant="card">
                  <OnOffSetting
                    scope={scope}
                    layer="camera"
                    path="analysis.face_recognition"
                    label="Face recognition"
                    look="checkbox"
                    checkboxLabel="Recognize faces on this camera"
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

export interface CamerasSectionProps {
  devices: readonly Device[] | null;
  /** The camera whose panel is open, from the address. */
  openId: string | null;
  names: ReadonlyMap<string, string>;
  /** After a camera's save (health is read again); the panel announces the save itself. */
  onSaved: () => void;
}

/** The cameras, as a dense table; a row opens the camera's panel with its overrides. */
export function CamerasSection({ devices, openId, names, onSaved }: CamerasSectionProps) {
  const open = devices?.find((device) => device.id === openId) ?? null;
  return (
    <>
      <p className={styles.facts}>
        A camera uses the global settings until one is set for it. Choose a camera to see and change
        its own.
      </p>
      <div className={`${styles.tableWrap} ${styles.below}`}>
        <Table
          label="Cameras"
          columns={COLUMNS}
          rows={devices ?? []}
          rowKey={(device) => device.id}
          empty={devices === null ? 'Loading cameras…' : 'No cameras yet.'}
          selection={{
            columnKey: 'name',
            selectedKey: open?.id ?? null,
            onSelect: (id) => {
              window.location.hash = cameraHref(id);
            },
          }}
        />
      </div>
      <ActionLinks className={styles.below}>
        <a href={areaHref('devices')} className={styles.link}>
          Add a camera
        </a>
        <a href={areaHref('devices')} className={styles.link}>
          Manage cameras
        </a>
      </ActionLinks>
      {open && (
        <CameraPanel
          key={open.id}
          device={open}
          names={names}
          onSaved={onSaved}
          onClose={() => {
            window.location.hash = cameraHref();
          }}
        />
      )}
    </>
  );
}
