import { X } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Chip.module.css';

export interface ChipProps {
  label: string;
  /** Shows the 20 px avatar box before the label. */
  avatar?: boolean;
  /** When given, the chip ends with a remove button. */
  onRemove?: () => void;
  className?: string;
}

export function Chip({ label, avatar = false, onRemove, className }: ChipProps) {
  return (
    <span
      className={cx(
        styles.chip,
        !avatar && styles.noAvatar,
        onRemove && styles.removable,
        className,
      )}
    >
      {avatar && <span className={styles.avatar} aria-hidden="true" />}
      <span className={styles.label} title={label}>
        {label}
      </span>
      {onRemove && (
        <button
          type="button"
          className={styles.remove}
          aria-label={`Remove ${label}`}
          onClick={onRemove}
        >
          <Icon icon={X} size="sm" />
        </button>
      )}
    </span>
  );
}

/** The 32 px bordered field that holds chips. */
export function ChipField({ children, className }: { children: ReactNode; className?: string }) {
  return <div className={cx(styles.field, className)}>{children}</div>;
}
