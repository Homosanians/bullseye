import type { ReactNode } from 'react';
import { cx } from './cx';
import styles from './ToggleChip.module.css';

export interface ToggleChipProps {
  /** On: the chip is the one chosen (or one of those shown), drawn in the accent colour. */
  pressed: boolean;
  onPress: () => void;
  children: ReactNode;
  /** The name read out, when the words shown are not all of it ("Person, 3 today"). */
  'aria-label'?: string;
  className?: string;
}

/**
 * A round chip that is on or off (`aria-pressed`): the feed's picker on a phone, the kinds of
 * today's alerts, and an analysis replay's overlay layers (`ReplayLayerChips`). One look for every
 * such chip; a row of them is the screen's (a strip or a wrap).
 */
export function ToggleChip({
  pressed,
  onPress,
  children,
  'aria-label': label,
  className,
}: ToggleChipProps) {
  return (
    <button
      type="button"
      className={cx(styles.toggleChip, className)}
      aria-pressed={pressed}
      aria-label={label}
      onClick={onPress}
    >
      {children}
    </button>
  );
}
