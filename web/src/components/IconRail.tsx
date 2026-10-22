import type { LucideIcon } from 'lucide-react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './IconRail.module.css';

export interface RailItem {
  id: string;
  /** The link's accessible name and tooltip; the rail shows icons only. */
  label: string;
  icon: LucideIcon;
  href: string;
  /** An alert count drawn over the icon; none or 0 draws nothing. */
  badge?: number;
}

export interface IconRailProps {
  /** Names the navigation landmark. */
  label?: string;
  /** Main areas, at the top. */
  items: readonly RailItem[];
  /** Settings group, pinned to the bottom. */
  footerItems?: readonly RailItem[];
  activeId: string | null;
  className?: string;
}

/** The count over an icon: drawn only; the link's name says it in words (`navLabel`). */
export function CountBadge({ count, className }: { count?: number; className?: string }) {
  if (!count) return null;
  return (
    <span className={cx(styles.badge, className)} data-testid="nav-badge" aria-hidden="true">
      {count > 99 ? '99+' : count}
    </span>
  );
}

/** The link's name: the label, and the alert count when there is one. */
export function navLabel(item: RailItem): string {
  return item.badge ? `${item.label}, ${String(item.badge)} alerts` : item.label;
}

function RailList({ items, activeId }: { items: readonly RailItem[]; activeId: string | null }) {
  return (
    <ul className={styles.list}>
      {items.map((item) => (
        <li key={item.id}>
          <a
            href={item.href}
            aria-label={navLabel(item)}
            title={item.label}
            aria-current={item.id === activeId ? 'page' : undefined}
            className={styles.item}
          >
            <Icon icon={item.icon} size="rail" />
            <CountBadge count={item.badge} />
          </a>
        </li>
      ))}
    </ul>
  );
}

/** The slim icon rail: plain links, so Tab and Enter work without extra code. */
export function IconRail({
  label = 'Main',
  items,
  footerItems = [],
  activeId,
  className,
}: IconRailProps) {
  return (
    <nav aria-label={label} className={cx(styles.rail, className)}>
      <RailList items={items} activeId={activeId} />
      {footerItems.length > 0 && <RailList items={footerItems} activeId={activeId} />}
    </nav>
  );
}
