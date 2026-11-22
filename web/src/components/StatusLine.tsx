import { TriangleAlert, type LucideIcon } from 'lucide-react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './StatusLine.module.css';

export interface StatusLineProps {
  /** One line: what is off and what happens next ("The footage could not be loaded. Trying again."). */
  children: string;
  /** A small mark before the line; a warning triangle by default. */
  icon?: LucideIcon;
  /** `danger` only when the person must act; a state the app recovers from itself stays muted. */
  tone?: 'muted' | 'danger';
  className?: string;
  'data-testid'?: string;
}

/**
 * A state under a timeline, in a player or a bar (patterns/feedback.md, Error): one muted line
 * with a small icon, said politely. Never raw red text under a player.
 */
export function StatusLine({
  children,
  icon = TriangleAlert,
  tone = 'muted',
  className,
  'data-testid': testId,
}: StatusLineProps) {
  return (
    <p role="status" className={cx(styles.line, className)} data-tone={tone} data-testid={testId}>
      <Icon icon={icon} size="xs" className={styles.icon} />
      <span>{children}</span>
    </p>
  );
}
