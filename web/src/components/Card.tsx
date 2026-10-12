import type { LucideIcon } from 'lucide-react';
import { useId, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Card.module.css';

export interface CardProps {
  /** Header title. Without it the card is a plain container. */
  title?: string;
  icon?: LucideIcon;
  /** Content at the right end of the header, such as a text link. */
  action?: ReactNode;
  /** Accent border, as on the card that currently has the user's attention. */
  focused?: boolean;
  /** 8 px padding instead of 16 px (filter sidebar). */
  tight?: boolean;
  children?: ReactNode;
  className?: string;
}

export function Card({
  title,
  icon,
  action,
  focused = false,
  tight = false,
  children,
  className,
}: CardProps) {
  const titleId = useId();

  return (
    <section
      aria-labelledby={title ? titleId : undefined}
      className={cx(styles.card, focused && styles.focused, tight && styles.tight, className)}
    >
      {title && (
        <header className={styles.header}>
          {icon && <Icon icon={icon} className={styles.icon} />}
          <h2 id={titleId}>{title}</h2>
          {action && <span className={styles.action}>{action}</span>}
        </header>
      )}
      {children}
    </section>
  );
}
