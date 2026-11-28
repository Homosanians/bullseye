import { KeyRound } from 'lucide-react';
import type { Device, HealthAlert } from '../../api/types';
import { StatusText } from '../../components/ActionLinks';
import { Icon } from '../../components/Icon';
import { StatusDot } from '../../components/StatusDot';
import { Truncate } from '../../components/Truncate';
import { statusDot, statusWord } from '../deviceLook';
import { RECORDING_MODE_LABEL, statusLabel } from '../format';
import { AlertBadge } from './AlertBadge';
import { resolutionClass, resolutionLabel } from './deviceFilters';
import styles from './devices.module.css';
import { RelativeTime } from './RelativeTime';

const NO_ALERTS: ReadonlyMap<string, HealthAlert[]> = new Map();

/** The columns a phone row can end with: the table's, but the name and status it always shows. */
export const DETAIL_COLUMNS = [
  { value: 'model', label: 'Model' },
  { value: 'address', label: 'Address' },
  { value: 'lastEvent', label: 'Last event' },
  { value: 'recordingMode', label: 'Recording mode' },
  { value: 'resolution', label: 'Recording resolution' },
] as const;

export type DetailColumn = (typeof DETAIL_COLUMNS)[number]['value'];

const isDetail = (key: string): key is DetailColumn =>
  DETAIL_COLUMNS.some((column) => column.value === key);

/**
 * The column a phone row ends with: the one chosen in the sheet's Show, else the column the list
 * is sorted by, else (sorted by name or status, which the row shows anyway) the model.
 */
export function phoneDetail(sortKey: string, chosen: DetailColumn | null): DetailColumn {
  if (chosen) return chosen;
  return isDetail(sortKey) ? sortKey : 'model';
}

/**
 * One camera's value in one of the detail columns, as the table's cell draws it: the same words,
 * the same dash for nothing yet ("No events yet", "Not measured yet").
 */
export function DeviceDetail({ device, column }: { device: Device; column: DetailColumn }) {
  switch (column) {
    case 'model':
      return <Truncate>{device.model}</Truncate>;
    case 'address':
      return <Truncate>{device.address}</Truncate>;
    case 'lastEvent':
      return <RelativeTime at={device.lastEventAt} />;
    case 'recordingMode':
      return <>{RECORDING_MODE_LABEL[device.recordingMode]}</>;
    case 'resolution': {
      const size = resolutionClass(device);
      return size === 'unknown' ? (
        <span aria-label="Not measured yet">–</span>
      ) : (
        <>{resolutionLabel(size)}</>
      );
    }
  }
}

export interface DeviceRowsProps {
  devices: readonly Device[];
  /** The column each row ends with (`phoneDetail`). */
  endColumn: DetailColumn;
  /** The camera whose panel is open, if any. */
  selectedId: string | null;
  /** Cameras that need their login entered again. */
  needsLogin: ReadonlySet<string>;
  /** The health alerts by camera id; a camera with one gets the warning glyph in its dot's place. */
  alerts?: ReadonlyMap<string, HealthAlert[]>;
  onSelect: (id: string) => void;
  /** Names the list; "Devices" unless another screen says otherwise. */
  label?: string;
}

/**
 * The cameras on a phone, where the table has no room (variant A): one dense
 * row each, hairlines between. The state dot (for a camera with a warning, the warning glyph in
 * its place, its 44 px touch target laid over the padding and the gap, never over the words), the
 * name, the status word, and at the end one detail: the sorted
 * column's value, or the one chosen in Show. The whole row is the target: the name's button is
 * stretched over it.
 */
export function DeviceRows({
  devices,
  endColumn: detail,
  selectedId,
  needsLogin,
  alerts = NO_ALERTS,
  onSelect,
  label = 'Devices',
}: DeviceRowsProps) {
  const detailLabel = DETAIL_COLUMNS.find((column) => column.value === detail)?.label ?? '';
  return (
    <ul className={styles.rows} aria-label={label}>
      {devices.map((device) => (
        <li
          key={device.id}
          className={styles.row}
          data-selected={device.id === selectedId ? '' : undefined}
        >
          <span className={styles.rowLead} data-lead="">
            {alerts.get(device.id)?.length ? (
              // The warning takes the dot's place; the status word still says the state.
              <AlertBadge
                name={device.name}
                alerts={alerts.get(device.id)}
                compact
                keepPlace
                className={styles.rowAlert}
              />
            ) : (
              <StatusDot tone={statusDot(device.status)} />
            )}
          </span>
          <button
            type="button"
            className={styles.rowName}
            data-row-select=""
            aria-pressed={device.id === selectedId}
            // The focusable element carries the full name, for keyboard users.
            title={device.name}
            onClick={() => {
              onSelect(device.id);
            }}
          >
            <Truncate>{device.name}</Truncate>
          </button>
          <span className={styles.rowStatus} data-status="">
            <StatusText tone={statusWord(device.status)}>{statusLabel(device.status)}</StatusText>
            {needsLogin.has(device.id) && (
              <span className={styles.loginMark} title="Needs its login">
                <Icon icon={KeyRound} size="sm" />
                <span className="sr-only">, needs its login</span>
              </span>
            )}
          </span>
          <span className={styles.rowDetail} data-detail={detail}>
            <span className="sr-only">{detailLabel}: </span>
            <DeviceDetail device={device} column={detail} />
          </span>
        </li>
      ))}
    </ul>
  );
}
