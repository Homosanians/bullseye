import { Inbox, type LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './EmptyState.module.css';

export interface EmptyStateProps {
  /** One plain line naming what is empty: "Nothing from Dune yet". No full stop, no "Loading…". */
  children: ReactNode;
  /** A muted pictogram over the line; an inbox by default. */
  icon?: LucideIcon;
  /**
   * A muted second line under it, only where the line alone cannot say what happens next: the
   * connection state's "Bullseye is starting or the network is down. Trying again on its own."
   */
  detail?: ReactNode;
  /**
   * The one way on ("Show all events"); left out where there is none. With an `icon` it is a button,
   * not a link: it makes the list's first item here ("Add a person") rather than leads elsewhere.
   */
  action?: { label: string; onClick: () => void; icon?: LucideIcon };
  /** Tight, for a row of a fixed height (Live's phone Alerts strip): less room around it, centred. */
  compact?: boolean;
  className?: string;
}

/**
 * A list with nothing in it: a muted icon, one plain line naming what is
 * empty, and at most one action that leads somewhere that has something. Said politely when it
 * appears. Never a bare "No events yet." line, and never a loading text: a list still loading is
 * its skeleton.
 */
export function EmptyState({
  children,
  icon = Inbox,
  detail,
  action,
  compact = false,
  className,
}: EmptyStateProps) {
  return (
    <div
      className={cx(styles.empty, compact && styles.compact, className)}
      role="status"
      data-testid="empty-state"
    >
      <Icon icon={icon} className={styles.icon} />
      <p className={styles.line}>{children}</p>
      {detail !== undefined && <p className={styles.detail}>{detail}</p>}
      {action !== undefined && (
        <Button variant={action.icon === undefined ? 'link' : 'secondary'} onClick={action.onClick}>
          {action.icon !== undefined && <Icon icon={action.icon} size="sm" />}
          {action.label}
        </Button>
      )}
    </div>
  );
}
