import { cx } from './cx';
import styles from './StatusDot.module.css';

export type StatusTone = 'success' | 'info' | 'warning' | 'danger' | 'neutral';

export interface StatusDotProps {
  tone?: StatusTone;
  /** What the colour means, for people who cannot see it. Omit when the text beside it says so. */
  label?: string;
  className?: string;
}

export function StatusDot({ tone = 'success', label, className }: StatusDotProps) {
  return (
    <span
      role={label ? 'img' : undefined}
      aria-label={label}
      aria-hidden={label ? undefined : true}
      data-tone={tone}
      className={cx(styles.dot, styles[tone], className)}
    />
  );
}
