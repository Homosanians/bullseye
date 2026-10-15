import { BellRing, Cctv, Info, SlidersHorizontal, Webcam, type LucideIcon } from 'lucide-react';
import { useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { Device, DeviceKind, DeviceStatus } from '../../api/types';
import { ActionLinks, StatusText, type StatusWordTone } from '../../components/ActionLinks';
import { Collapsible } from '../../components/Collapsible';
import { Icon } from '../../components/Icon';
import { SettingGroup, StackedRows } from '../../components/SettingRow';
import { KeyValueList, SidePanel } from '../../components/SidePanel';
import { StatusDot, type StatusTone } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { areaHref } from '../areas';
import { RECORDING_MODE_LABEL, STATUS_LABEL } from '../format';
import { OnOffSetting } from './fields';
import { SaveBar, ScopeLoading, SectionForm } from './SectionForm';
import { RECORDING_PATHS, RecordingRows, RETENTION_PATHS, RetentionRows } from './sections';
import styles from './settings.module.css';
import { useSettingsScope, type SettingsScope } from './useSettingsScope';
import { navigate } from '../../navigation';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';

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
    width: 104,
    render: (device) => (
      <StatusText tone={WORD[device.status]}>{STATUS_LABEL[device.status]}</StatusText>
    ),
  },
  { key: 'model', header: 'Model', width: 120, render: (device) => device.model },
  { key: 'address', header: 'Address', width: 120, render: (device) => device.address },
  {
    key: 'mode',
    header: 'Recording',
    width: 96,
    render: (device) => RECORDING_MODE_LABEL[device.recordingMode],
  },
];

/** On a phone the table keeps the state, the name (the row's button) and the status. */
const PHONE_COLUMNS = COLUMNS.filter((column) => ['dot', 'name', 'status'].includes(column.key));

const PANEL_PATHS = [...RECORDING_PATHS, ...RETENTION_PATHS, 'analysis.face_recognition'] as const;

type PanelTab = 'overview' | 'settings';

/** One camera's panel: the facts, and its overrides of the global settings. */
function CameraPanel({
  device,
  names,
  global,
  modal,
  onClose,
  onSaved,
  onDirty,
}: {
  device: Device;
  names: ReadonlyMap<string, string>;
  /** The global layer: what a camera inherits. */
  global: SettingsScope;
  modal: boolean;
  onClose: () => void;
  onSaved: () => void;
  /** Tells the page how many unsaved changes the panel holds (0 when it goes). */
  onDirty: (count: number) => void;
}) {
  const api = useApi();
  const [tab, setTab] = useState<PanelTab>('overview');
  // The panel says a save itself (on a phone the page behind it is inert, so the page toast would
  // not be read out). The time makes each save's text new, so a second save is announced too.
  const [savedText, setSavedText] = useState<string | null>(null);
  const scope = useSettingsScope({
    layer: 'camera',
    load: () => api.getCameraSettings(device.id),
    update: (request) => api.updateCameraSettings(device.id, request),
    ownPaths: PANEL_PATHS,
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
  const main = device.streams.find((stream) => stream.role === 'main');
  const overrides = PANEL_PATHS.filter((path) => scope.stored(path)?.source === 'camera').length;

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
              <div className={styles.panelSection}>
                <Collapsible
                  title="Advanced"
                  variant="card"
                  forceOpen={scope.errors['analysis.face_recognition'] !== undefined}
                >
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
  /** The global layer, for what a camera inherits. */
  global: SettingsScope;
  /** After a camera's save (health is read again); the panel announces the save itself. */
  onSaved: () => void;
  /** The open panel's count of unsaved changes, for the page's leave guard. */
  onDirty: (count: number) => void;
}

/**
 * The cameras, as a dense table; a row opens the camera's panel with its overrides, docked
 * beside the table (which narrows), or over the page on a phone. Another row swaps the panel
 * (the page asks first when it holds unsaved changes); when it closes, the focus returns to the
 * camera's row.
 */
export function CamerasSection({
  devices,
  openId,
  names,
  global,
  onSaved,
  onDirty,
}: CamerasSectionProps) {
  const open = devices?.find((device) => device.id === openId) ?? null;
  const phone = useMediaQuery(PHONE_QUERY);
  const tableArea = useRef<HTMLDivElement>(null);
  const lastOpen = useRef<Device | null>(null);

  // When the panel closes, the focus goes back to the row of the camera it showed.
  useEffect(() => {
    const was = lastOpen.current;
    lastOpen.current = open;
    if (was && !open) {
      const rowButton = Array.from(
        tableArea.current?.querySelectorAll<HTMLButtonElement>('table button') ?? [],
      ).find((button) => button.textContent === was.name);
      rowButton?.focus();
    }
  }, [open]);

  return (
    <div className={open && !phone ? styles.dockedRoom : undefined}>
      <p className={styles.facts}>
        A camera uses the global settings until one is set for it. Choose a camera to see and change
        its own.
      </p>
      <div ref={tableArea} className={`${styles.tableWrap} ${styles.below}`}>
        <Table
          label="Cameras"
          columns={phone ? PHONE_COLUMNS : COLUMNS}
          rows={devices ?? []}
          rowKey={(device) => device.id}
          empty={devices === null ? 'Loading cameras…' : 'No cameras yet.'}
          selection={{
            columnKey: 'name',
            selectedKey: open?.id ?? null,
            onSelect: (id) => {
              navigate(cameraHref(id));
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
          global={global}
          modal={phone}
          onSaved={onSaved}
          onDirty={onDirty}
          onClose={() => {
            // The panel asked already when it held unsaved changes.
            navigate(cameraHref(), { force: true });
          }}
        />
      )}
    </div>
  );
}
