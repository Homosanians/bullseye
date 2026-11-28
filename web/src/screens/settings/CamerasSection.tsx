import { Camera } from 'lucide-react';
import { useEffect, useRef } from 'react';
import type { Device } from '../../api/types';
import { ActionLinks, StatusText } from '../../components/ActionLinks';
import { EmptyState } from '../../components/EmptyState';
import { Icon } from '../../components/Icon';
import { SettingNote } from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { StatusDot } from '../../components/StatusDot';
import { Table, type TableColumn } from '../../components/Table';
import { SETTINGS_CAMERA_UNDOCKED_QUERY } from '../../breakpoints';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { navigate } from '../../navigation';
import { areaHref } from '../areas';
import { DEVICE_KIND, statusDot, statusWord } from '../deviceLook';
import { DeviceRows } from '../devices/DeviceRows';
import { RECORDING_MODE_LABEL, statusLabel } from '../format';
import { CameraPanel, type CameraPanelTab } from './CameraPanel';
import { SectionForm } from './SectionForm';
import { AutotrackCard } from './AutotrackSettings';
import {
  CertificatesCard,
  FindingCamerasCard,
  PtzCard,
  WantedCameraSettingsCard,
} from './sections';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/** A camera's panel in Settings › Cameras; with `tab`, opened on that tab (`#/settings/cameras/gate/streams`). */
export const cameraHref = (id?: string, tab?: CameraPanelTab) =>
  `${areaHref('settings')}/cameras${id ? `/${encodeURIComponent(id)}` : ''}${id && tab ? `/${tab}` : ''}`;

const COLUMNS: readonly TableColumn<Device>[] = [
  {
    key: 'dot',
    header: 'State',
    hideHeader: true,
    kind: 'dot',
    width: 24,
    render: (device) => <StatusDot tone={statusDot(device.status)} />,
  },
  {
    key: 'type',
    header: 'Type',
    kind: 'type',
    width: 56,
    render: (device) => (
      <>
        <Icon icon={DEVICE_KIND[device.kind].icon} />
        <span className="sr-only">{DEVICE_KIND[device.kind].label}</span>
      </>
    ),
  },
  { key: 'name', header: 'Name', render: (device) => device.name },
  {
    key: 'status',
    header: 'Status',
    width: 104,
    render: (device) => (
      <StatusText tone={statusWord(device.status)}>{statusLabel(device.status)}</StatusText>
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

/** This section does not mark the cameras that need their login: Devices does. */
const NO_LOGINS: ReadonlySet<string> = new Set();

/** The Overview tab of a camera in Settings: its facts. */
export function CameraFacts({ device }: { device: Device }) {
  const main = device.streams.find((stream) => stream.role === 'main');
  return (
    <KeyValueList
      items={[
        {
          key: 'status',
          label: 'Status',
          value: (
            <StatusText tone={statusWord(device.status)}>{statusLabel(device.status)}</StatusText>
          ),
        },
        { key: 'model', label: 'Model', value: device.model },
        { key: 'address', label: 'Address', value: device.address },
        { key: 'mode', label: 'Recording', value: RECORDING_MODE_LABEL[device.recordingMode] },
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
  );
}

export interface CamerasSectionProps {
  devices: readonly Device[] | null;
  /** The camera whose panel is open, from the address. */
  openId: string | null;
  /** The tab the panel opens on, from the address (a link to a camera's Streams). */
  openTab?: CameraPanelTab;
  /** The module whose block the panel's Settings tab lands on, from the address. */
  openModule?: string;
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
 * beside the table (which narrows) from 1506 px, where the page keeps 600 px beside it, or over the
 * page below it (`SETTINGS_CAMERA_DOCK_MIN_PX`).
 * Another row swaps the panel (the page asks first when it holds unsaved changes); when it
 * closes, the focus returns to the camera's row.
 */
export function CamerasSection({
  devices,
  openId,
  openTab,
  openModule,
  names,
  global,
  onSaved,
  onDirty,
}: CamerasSectionProps) {
  const open = devices?.find((device) => device.id === openId) ?? null;
  const phone = useMediaQuery(PHONE_QUERY);
  // The camera's panel docks only where the page keeps 600 px beside it (breakpoints.ts).
  const docks = !useMediaQuery(SETTINGS_CAMERA_UNDOCKED_QUERY);
  const tableArea = useRef<HTMLDivElement>(null);
  const lastOpen = useRef<Device | null>(null);

  // When the panel closes, the focus goes back to the row of the camera it showed.
  useEffect(() => {
    const was = lastOpen.current;
    lastOpen.current = open;
    if (was && !open) {
      const rowButton = Array.from(
        tableArea.current?.querySelectorAll<HTMLButtonElement>('table button, [data-row-select]') ??
          [],
      ).find((button) => button.textContent === was.name);
      rowButton?.focus();
    }
  }, [open]);

  // A first load shows nothing; no cameras is an EmptyState with the way to add one.
  const noCameras =
    devices === null ? null : (
      <EmptyState
        icon={Camera}
        action={{
          label: 'Add a camera',
          onClick: () => {
            navigate(areaHref('devices'));
          },
        }}
      >
        No cameras yet
      </EmptyState>
    );

  return (
    <div className={open && docks ? styles.dockedRoomCamera : undefined}>
      <div className={styles.stack}>
        {global.settings !== null && (
          <SectionForm scope={global} name="Cameras">
            <FindingCamerasCard scope={global} />
            <CertificatesCard scope={global} />
            <PtzCard scope={global} />
            <AutotrackCard scope={global} />
            <WantedCameraSettingsCard scope={global} />
          </SectionForm>
        )}
        <SettingNote>
          A camera uses the global settings until one is set for it. Choose a camera to see and
          change its own.
        </SettingNote>
        <div ref={tableArea} className={styles.tableWrap}>
          {phone ? (
            // Cards, not a table, on a phone (as on the Devices screen).
            (devices ?? []).length === 0 ? (
              noCameras
            ) : (
              <DeviceRows
                label="Cameras"
                endColumn="model"
                devices={devices ?? []}
                selectedId={open?.id ?? null}
                needsLogin={NO_LOGINS}
                onSelect={(id) => {
                  navigate(cameraHref(id));
                }}
              />
            )
          ) : (
            <Table
              label="Cameras"
              columns={COLUMNS}
              rows={devices ?? []}
              rowKey={(device) => device.id}
              empty={noCameras}
              selection={{
                columnKey: 'name',
                selectedKey: open?.id ?? null,
                onSelect: (id) => {
                  navigate(cameraHref(id));
                },
              }}
            />
          )}
        </div>
        <ActionLinks>
          <a href={areaHref('devices')} className={styles.link}>
            Add a camera
          </a>
          <a href={areaHref('devices')} className={styles.link}>
            Manage cameras
          </a>
        </ActionLinks>
      </div>
      {open && (
        <CameraPanel
          key={open.id}
          device={open}
          initialTab={openTab}
          module={openModule}
          overview={<CameraFacts device={open} />}
          names={names}
          global={global}
          modal={!docks}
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
