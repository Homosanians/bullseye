import { TriangleAlert } from 'lucide-react';
import type { HealthAlert } from '../../api/types';
import { InfoTip } from '../../components/InfoTip';
import { healthLabel } from '../healthLabels';
import styles from './devices.module.css';

export interface AlertBadgeProps {
  /** The camera's name, for the button's name. */
  name: string;
  /** The health alerts that name this camera; the badge is drawn only when there is one. */
  alerts: readonly HealthAlert[] | undefined;
  /** The glyph alone, where the room is short; the words stay in the button's name. */
  compact?: boolean;
  /**
   * With `compact`: on touch the glyph keeps its 20 px place, its 44 px target 12 px over each side,
   * for a host that leaves those 12 px free (the phone rows, `DeviceRows`). Not in a table cell.
   */
  keepPlace?: boolean;
  className?: string;
}

/**
 * The mark of a camera the health report raises an alert about: a warning glyph and "Alert" (or
 * "2 alerts"), after the name. The tip lists each alert in the top bar's words. It is a state's
 * neighbour, not part of it: the status dot and word keep saying the connection, and nothing here
 * changes them. A button, so the keyboard reaches it and a tap opens the tip.
 */
export function AlertBadge({
  name,
  alerts,
  compact = false,
  keepPlace = false,
  className,
}: AlertBadgeProps) {
  if (!alerts || alerts.length === 0) return null;
  const text = alerts.length === 1 ? 'Warning' : `${alerts.length} warnings`;
  return (
    <InfoTip
      about={`the ${text.toLowerCase()} on ${name}`}
      badge={{ icon: TriangleAlert, text, compact, keepPlace }}
      buttonLabel={`${text} on ${name}`}
      placement="bottom"
      align="start"
      className={className}
    >
      <ul className={styles.alertList}>
        {alerts.map((alert, index) => (
          <li key={`${alert.kind}-${index}`}>{healthLabel(alert.kind)}</li>
        ))}
      </ul>
    </InfoTip>
  );
}
