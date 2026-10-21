import { ChevronLeft, ChevronRight, type LucideIcon } from 'lucide-react';
import type { ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './SettingsLayout.module.css';

export interface SettingsMenuItem {
  id: string;
  label: string;
  icon: LucideIcon;
  href: string;
}

export interface SettingsMenuProps {
  /** Names the navigation landmark. */
  label: string;
  /** Groups of items, drawn with a thin divider between them. */
  groups: readonly (readonly SettingsMenuItem[])[];
  /** The current section; null on the phone's menu page, where nothing is current. */
  activeId: string | null;
  /** Under the menu: the version and small links. */
  footer?: ReactNode;
  /** Over the first group: a field that searches the settings. */
  search?: ReactNode;
}

/**
 * The second-level menu of a settings area: an icon and a label per section, grouped, the
 * current one on a filled rounded background in the accent colour. Plain links, so the browser's
 * own Tab, Enter and history work; the current one is `aria-current="page"`.
 */
export function SettingsMenu({ label, groups, activeId, footer, search }: SettingsMenuProps) {
  return (
    <nav aria-label={label} className={styles.menu}>
      {search && (
        <div role="search" className={styles.search}>
          {search}
        </div>
      )}
      {groups.map((group, index) => (
        <ul key={index} className={styles.group}>
          {group.map((item) => (
            <li key={item.id}>
              <a
                href={item.href}
                aria-current={item.id === activeId ? 'page' : undefined}
                className={styles.item}
              >
                <Icon icon={item.icon} />
                <span className={styles.itemLabel}>{item.label}</span>
                <Icon icon={ChevronRight} size="sm" className={styles.itemChevron} />
              </a>
            </li>
          ))}
        </ul>
      ))}
      {footer && <div className={styles.footer}>{footer}</div>}
    </nav>
  );
}

export interface SettingsLayoutProps {
  menu: ReactNode;
  /** The section's title, over the content. */
  title?: string;
  /** Under the title: a `Tabs` capsule bar. */
  tabs?: ReactNode;
  /**
   * Phone width only: `menu` shows the menu as a page of its own (the content is hidden),
   * `content` the content with a link back to the menu, `search` the menu's search field over
   * the content (the search results), without the menu's items. On a wide screen both always
   * show.
   */
  phoneView: 'menu' | 'content' | 'search';
  /** Where the phone's back link goes. */
  backHref: string;
  backLabel?: string;
  children?: ReactNode;
}

/** The settings area: the menu column at the left, the content column at the right. */
export function SettingsLayout({
  menu,
  title,
  tabs,
  phoneView,
  backHref,
  backLabel = 'All settings',
  children,
}: SettingsLayoutProps) {
  return (
    <div
      className={cx(
        styles.layout,
        phoneView === 'menu' && styles.phoneMenu,
        phoneView === 'content' && styles.phoneContent,
        phoneView === 'search' && styles.phoneSearch,
      )}
    >
      <div className={styles.menuColumn}>{menu}</div>
      <div className={styles.content}>
        <a href={backHref} className={styles.back}>
          <Icon icon={ChevronLeft} size="sm" />
          {backLabel}
        </a>
        {title && (
          <h2 className={styles.title} tabIndex={-1} data-settings-title="">
            {title}
          </h2>
        )}
        {tabs && <div className={styles.tabs}>{tabs}</div>}
        {children}
      </div>
    </div>
  );
}
