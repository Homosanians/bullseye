import { ChevronRight, KeyRound } from 'lucide-react';
import type { Device, HealthAlert } from '../../api/types';
import { StatusText } from '../../components/ActionLinks';
import { Icon } from '../../components/Icon';
import { StatusDot } from '../../components/StatusDot';
import { Truncate } from '../../components/Truncate';
import { DEVICE_KIND, statusDot, statusWord } from '../deviceLook';
import { statusLabel } from '../format';
import { AlertBadge } from './AlertBadge';
import styles from './devices.module.css';

const NO_ALERTS: ReadonlyMap<string, HealthAlert[]> = new Map();

export interface DeviceCardsProps {
  devices: readonly Device[];
  /** The camera whose panel is open, if any. */
  selectedId: string | null;
  /** Cameras that need their login entered again. */
  needsLogin: ReadonlySet<string>;
  /** The health alerts by camera id; a camera with one gets a badge after its name. */
  alerts?: ReadonlyMap<string, HealthAlert[]>;
  onSelect: (id: string) => void;
  /** Names the list; "Devices" unless another screen says otherwise. */
  label?: string;
}

/**
 * The cameras as cards, for a phone, where a table has no room: the name, the status as a dot
 * and a word, the model, and a chevron to the detail. The whole card is the target: the name's
 * button is stretched over it.
 */
export function DeviceCards({
  devices,
  selectedId,
  needsLogin,
  alerts = NO_ALERTS,
  onSelect,
  label = 'Devices',
}: DeviceCardsProps) {
  return (
    <ul className={styles.cards} aria-label={label}>
      {devices.map((device) => (
        <li
          key={device.id}
          className={styles.card}
          data-selected={device.id === selectedId ? '' : undefined}
        >
          <span className={styles.cardKind} aria-hidden="true">
            <Icon icon={DEVICE_KIND[device.kind].icon} />
          </span>
          <div className={styles.cardBody}>
            <div className={styles.cardTitle}>
              <button
                type="button"
                className={
                  alerts.has(device.id)
                    ? `${styles.cardName} ${styles.cardNameBeside}`
                    : styles.cardName
                }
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
              <AlertBadge
                name={device.name}
                alerts={alerts.get(device.id)}
                className={styles.cardAlert}
              />
            </div>
            <span className={styles.cardStatus}>
              <StatusDot tone={statusDot(device.status)} />
              <StatusText tone={statusWord(device.status)}>{statusLabel(device.status)}</StatusText>
              {needsLogin.has(device.id) && (
                <span className={styles.loginMark} title="Needs its login">
                  <Icon icon={KeyRound} size="sm" />
                  <span className="sr-only">, needs its login</span>
                </span>
              )}
            </span>
            <Truncate className={styles.cardModel}>{device.model}</Truncate>
          </div>
          <Icon icon={ChevronRight} className={styles.cardChevron} />
        </li>
      ))}
    </ul>
  );
}
