import type { LucideIcon } from 'lucide-react';
import { Icon } from './Icon';
import styles from './IconTile.module.css';

/** The colour an icon tile says its notice in. */
export type IconTileTone = 'danger' | 'success' | 'warning' | 'accent' | 'neutral';

/**
 * A coloured icon tile (approved with the Notifications tab): a square of the
 * control's size, the icon in its tone over a light tint of it. Only the box's own notices have
 * one (camera offline, back online, storage, Bullseye offline, the recorder); a user's filter never
 * does. Decorative beside a name that says the same, so hidden from a screen reader.
 */
export function IconTile({ icon, tone }: { icon: LucideIcon; tone: IconTileTone }) {
  return (
    <span className={styles.tile} data-tone={tone} data-icon-tile="" aria-hidden="true">
      <Icon icon={icon} size="sm" />
    </span>
  );
}
