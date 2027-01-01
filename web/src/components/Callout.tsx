import { CircleAlert, Info, TriangleAlert, type LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Callout.module.css';

export type CalloutTone = 'info' | 'warning' | 'danger';

const ICON: Record<CalloutTone, LucideIcon> = {
  info: Info,
  warning: TriangleAlert,
  danger: CircleAlert,
};

export interface CalloutProps {
  tone?: CalloutTone;
  /** One or two sentences. */
  children: ReactNode;
  /** After the text: an inline text link ("Update permissions"), a `Button variant="link"`. */
  action?: ReactNode;
  className?: string;
}

/**
 * A soft-coloured box with an icon, a sentence or two and an optional inline link. Static: for a
 * message that appears in answer to something, put it in a live region (an `alert` or `Status`).
 */
export function Callout({ tone = 'info', children, action, className }: CalloutProps) {
  return (
    <div className={cx(styles.callout, styles[tone], className)} data-tone={tone}>
      <Icon icon={ICON[tone]} className={styles.icon} />
      <div className={styles.body}>
        <div>{children}</div>
        {action && <div className={styles.action}>{action}</div>}
      </div>
    </div>
  );
}
