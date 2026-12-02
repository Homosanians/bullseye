import { ChevronRight, type LucideIcon } from 'lucide-react';
import { useId, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Card.module.css';
import { TitleCount, type CountValue } from './TitleCount';

export interface CardProps {
  /** Header title. Without it the card is a plain container. */
  title?: string;
  /** How many the card holds, after its title (`TitleCount`): "Health 3", "History 5+". */
  count?: CountValue;
  /** No count while it is 0: the title alone (`TitleCount` `hideZero`). */
  hideZero?: boolean;
  icon?: LucideIcon;
  /** Content at the right end of the header, such as a text link. */
  action?: ReactNode;
  /** After the title: a status mark (a `StatusDot`, a warning icon). */
  status?: ReactNode;
  /** The title links to the card's page, with a chevron after it ("Recent detections >"). */
  href?: string;
  /** Accent border, as on the card that currently has the user's attention. */
  focused?: boolean;
  /** 8 px padding instead of 16 px (filter sidebar). */
  tight?: boolean;
  children?: ReactNode;
  className?: string;
}

export function Card({
  title,
  count,
  hideZero = false,
  icon,
  action,
  status,
  href,
  focused = false,
  tight = false,
  children,
  className,
}: CardProps) {
  const titleId = useId();
  const named =
    count === undefined ? title : <TitleCount title={title} count={count} hideZero={hideZero} />;

  return (
    <section
      aria-labelledby={title ? titleId : undefined}
      className={cx(styles.card, focused && styles.focused, tight && styles.tight, className)}
    >
      {title && (
        <header className={styles.header}>
          {icon && <Icon icon={icon} className={styles.icon} />}
          <h2 id={titleId}>
            {href ? (
              <a href={href} className={styles.titleLink}>
                {named}
                <Icon icon={ChevronRight} size="sm" />
              </a>
            ) : (
              named
            )}
          </h2>
          {status}
          {action && <span className={styles.action}>{action}</span>}
        </header>
      )}
      {children}
    </section>
  );
}
