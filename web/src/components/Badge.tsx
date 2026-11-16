import type { LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Badge.module.css';

export interface BadgeProps {
  /** `solid`: 20 px, white on accent. `subtle`: 16 px, accent on the accent tint. */
  variant?: 'solid' | 'subtle';
  /** `accent` (the default), `neutral`: a quiet fact that is not the one to look at ("Not installed", "Built in", a module model's "Not in use", beside an accent "In use"), `warning`: a state that needs a look ("Not getting through", "Needs models"), or `danger`: a state that stopped something ("Failed"); each in its colours, always with its word. */
  tone?: 'accent' | 'neutral' | 'warning' | 'danger';
  icon?: LucideIcon;
  children: ReactNode;
  className?: string;
}

export function Badge({
  variant = 'solid',
  tone = 'accent',
  icon,
  children,
  className,
}: BadgeProps) {
  return (
    <span
      className={cx(
        styles.badge,
        variant === 'subtle' && styles.subtle,
        tone === 'neutral' && styles.neutral,
        tone === 'warning' && styles.warning,
        tone === 'danger' && styles.danger,
        className,
      )}
    >
      {icon && <Icon icon={icon} size="xs" />}
      {children}
    </span>
  );
}
