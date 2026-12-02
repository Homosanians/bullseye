import { Ellipsis } from 'lucide-react';
import { useEffect, useState, type ReactNode } from 'react';
import { BottomSheet } from './BottomSheet';
import styles from './BottomNav.module.css';
import { cx } from './cx';
import { Icon } from './Icon';
import { CountBadge, navLabel, type RailItem } from './IconRail';

export interface BottomNavProps {
  /** Names the navigation landmark. */
  label?: string;
  /** The bar's own items, at most four: the fifth place is More. */
  items: readonly RailItem[];
  /** What More lists: the areas that do not fit in the bar. */
  moreItems: readonly RailItem[];
  activeId: string | null;
  /** The rest of the More sheet, under the links: the account, the theme. */
  more?: ReactNode;
  className?: string;
}

/**
 * The phone's navigation: a bar fixed to the bottom of the screen with the main areas as icons
 * with their names under them, and More, which opens a sheet with the others and the account.
 * Every target is 48 px or more; the bar keeps clear of the home indicator.
 */
export function BottomNav({
  label = 'Main',
  items,
  moreItems,
  activeId,
  more,
  className,
}: BottomNavProps) {
  const [open, setOpen] = useState(false);
  // A link in the account part (`more`, such as Preferences) leaves too: the sheet closes with the address.
  useEffect(() => {
    if (!open) return;
    const close = () => {
      setOpen(false);
    };
    window.addEventListener('hashchange', close);
    return () => {
      window.removeEventListener('hashchange', close);
    };
  }, [open]);
  const moreActive = moreItems.some((item) => item.id === activeId);
  const moreBadge = moreItems.reduce((sum, item) => sum + (item.badge ?? 0), 0);

  return (
    <nav aria-label={label} className={cx(styles.bar, className)}>
      <ul className={styles.list}>
        {items.map((item) => (
          <li key={item.id} className={styles.cell}>
            <a
              href={item.href}
              aria-label={navLabel(item)}
              aria-current={item.id === activeId ? 'page' : undefined}
              className={styles.item}
            >
              <Icon icon={item.icon} size="rail" />
              <CountBadge count={item.badge} className={styles.badge} />
              <span className={styles.name} aria-hidden="true">
                {item.label}
              </span>
            </a>
          </li>
        ))}
        <li className={styles.cell}>
          <button
            type="button"
            className={styles.item}
            aria-haspopup="dialog"
            aria-expanded={open}
            data-active={moreActive ? '' : undefined}
            aria-current={moreActive ? 'true' : undefined}
            aria-label={moreBadge ? `More, ${String(moreBadge)} alerts` : 'More'}
            onClick={() => {
              setOpen(true);
            }}
          >
            <Icon icon={Ellipsis} size="rail" />
            <CountBadge count={moreBadge} className={styles.badge} />
            <span className={styles.name} aria-hidden="true">
              More
            </span>
          </button>
        </li>
      </ul>
      {open && (
        <BottomSheet
          title="More"
          onClose={() => {
            setOpen(false);
          }}
        >
          <ul className={styles.moreList}>
            {moreItems.map((item) => (
              <li key={item.id}>
                <a
                  href={item.href}
                  aria-current={item.id === activeId ? 'page' : undefined}
                  className={styles.moreItem}
                  onClick={() => {
                    setOpen(false);
                  }}
                >
                  <Icon icon={item.icon} />
                  <span className={styles.moreName}>{item.label}</span>
                  <CountBadge count={item.badge} className={styles.moreBadge} />
                </a>
              </li>
            ))}
          </ul>
          {more}
        </BottomSheet>
      )}
    </nav>
  );
}
