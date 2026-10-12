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

function RailList({ items, activeId }: { items: readonly RailItem[]; activeId: string | null }) {
  return (
    <ul className={styles.list}>
      {items.map((item) => (
        <li key={item.id}>
          <a
            href={item.href}
            aria-label={item.label}
            title={item.label}
            aria-current={item.id === activeId ? 'page' : undefined}
            className={styles.item}
          >
            <Icon icon={item.icon} size="rail" />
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
