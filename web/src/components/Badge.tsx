import type { LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Badge.module.css';

export interface BadgeProps {
  /** `solid`: 20 px, white on accent. `subtle`: 16 px, accent on the accent tint. */
  variant?: 'solid' | 'subtle';
  /** `accent` (the default) or `warning`: a state that needs a look ("Not getting through"), in the warning colours, always with its word. */
  tone?: 'accent' | 'warning';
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
        tone === 'warning' && styles.warning,
        className,
      )}
    >
      {icon && <Icon icon={icon} size="xs" />}
      {children}
    </span>
  );
}
