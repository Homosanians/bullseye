import { Children, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './ActionLinks.module.css';

/**
 * Text-link actions in a row, a short vertical divider between them: "Create new | Manage" under
 * a table, "Download  Restore" in a setting row. Give it `Button variant="link"`s or links.
 */
export function ActionLinks({
  children,
  divided = true,
  label,
  className,
}: {
  children: ReactNode;
  /** The short divider between the links (default); without it they are 16 px apart. */
  divided?: boolean;
  /** Names the group when its links need context ("Cameras"). */
  label?: string;
  className?: string;
}) {
  const items = Children.toArray(children).filter(Boolean);
  return (
    <div
      role={label ? 'group' : undefined}
      aria-label={label}
      className={cx(styles.links, divided && styles.divided, className)}
    >
      {items.map((item, index) => (
        <span key={index} className={styles.item}>
          {item}
        </span>
      ))}
    </div>
  );
}

export type StatusWordTone = 'success' | 'info' | 'warning' | 'danger' | 'muted';

/**
 * A status said in words, coloured where the colour carries meaning ("Online", "Offline",
 * "Excellent"). The text variants of the status colours pass 4.5:1.
 */
export function StatusText({
  tone,
  children,
  className,
}: {
  tone: StatusWordTone;
  children: ReactNode;
  className?: string;
}) {
  return <span className={cx(styles[tone], className)}>{children}</span>;
}
