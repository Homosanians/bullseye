import type { LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Readings.module.css';

export interface Reading {
  key: string;
  /** A 16 px glyph before the text. */
  icon?: LucideIcon;
  /** Short words: "Online", "Recording always", "No events yet". */
  text: ReactNode;
  /** Colour for a reading that carries meaning (a camera offline); the words say it too. */
  tone?: 'success' | 'info' | 'muted' | 'warning' | 'danger';
}

/**
 * A row of small reading chips at the top of a side panel's overview: the state of the thing at a
 * glance, each a glyph and a few words in a light capsule. A list named by `label`.
 */
export function Readings({
  label,
  items,
  className,
}: {
  label: string;
  items: readonly Reading[];
  className?: string;
}) {
  return (
    <ul aria-label={label} className={cx(styles.readings, className)}>
      {items.map((item) => (
        <li key={item.key} className={cx(styles.reading, item.tone && styles[item.tone])}>
          {item.icon && <Icon icon={item.icon} size="sm" />}
          <span>{item.text}</span>
        </li>
      ))}
    </ul>
  );
}

/**
 * The full-width soft action under the readings, for the thing's main related page ("View
 * recordings"): a link on the bar fill with accent text and a glyph.
 */
export function SoftLink({
  href,
  icon,
  children,
  className,
}: {
  href: string;
  icon?: LucideIcon;
  children: ReactNode;
  className?: string;
}) {
  return (
    <a href={href} className={cx(styles.softLink, className)}>
      {icon && <Icon icon={icon} size="sm" />}
      {children}
    </a>
  );
}
