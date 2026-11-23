import type { LucideIcon } from 'lucide-react';
import { useEffect, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Tabs.module.css';

export interface TabItem<Value extends string> {
  value: Value;
  /** Visible text; for `icons` tabs it is the tab's name and tooltip only. */
  label: string;
  icon?: LucideIcon;
}

export interface TabsProps<Value extends string> {
  /** Names the tab list. */
  label: string;
  tabs: readonly TabItem<Value>[];
  value: Value;
  onChange: (value: Value) => void;
  /**
   * A prefix for the ids: tab `${idBase}-tab-${value}` controls panel `${idBase}-panel-${value}`.
   * Give the same base to `TabPanel`.
   */
  idBase: string;
  /** `capsule` (default): text tabs in a rounded track. `icons`: equal-width icon tabs. */
  variant?: 'capsule' | 'icons';
  className?: string;
}

export const tabId = (idBase: string, value: string) => `${idBase}-tab-${value}`;
export const panelId = (idBase: string, value: string) => `${idBase}-panel-${value}`;

/**
 * A tab bar: the capsule tabs at the top of a settings section, or the icon tabs of a side panel.
 * One tab stop (the selected tab); the arrow keys, Home and End move between tabs and select
 * them as they go, as the tabs pattern of the ARIA practices describes.
 */
export function Tabs<Value extends string>({
  label,
  tabs,
  value,
  onChange,
  idBase,
  variant = 'capsule',
  className,
}: TabsProps<Value>) {
  const list = useRef<HTMLDivElement>(null);
  const listed = tabs.map((tab) => tab.value).join();
  // Section tabs wider than a phone scroll in their own track: the selected one is kept in view, on
  // open, on change, and when a tab listed late (the modules come after the page) moves the rest.
  // Again when the track or a tab changes size: a resize, a turned phone, a font that loads late.
  // Only the track scrolls (as `scrollIntoView` with `inline: 'nearest'` would,
  // without moving the page or a panel up or down).
  useEffect(() => {
    const track = list.current;
    if (!track) return;
    const keepInView = () => {
      const tab = track.querySelector<HTMLElement>(`#${CSS.escape(tabId(idBase, value))}`);
      if (!tab) return;
      // Inside the track's padding: the tab at an end keeps the inset it has at rest.
      const style = getComputedStyle(track);
      const box = track.getBoundingClientRect();
      const left = box.left + (parseFloat(style.paddingLeft) || 0);
      const right = box.right - (parseFloat(style.paddingRight) || 0);
      const place = tab.getBoundingClientRect();
      if (place.left < left) track.scrollLeft -= left - place.left;
      else if (place.right > right) track.scrollLeft += place.right - right;
    };
    keepInView();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(keepInView);
    observer.observe(track);
    for (const tab of track.querySelectorAll('[role="tab"]')) observer.observe(tab);
    return () => {
      observer.disconnect();
    };
  }, [idBase, value, listed]);

  function onKeyDown(event: KeyboardEvent<HTMLButtonElement>) {
    const index = tabs.findIndex((tab) => tab.value === value);
    const last = tabs.length - 1;
    const next =
      event.key === 'ArrowRight'
        ? index === last
          ? 0
          : index + 1
        : event.key === 'ArrowLeft'
          ? index === 0
            ? last
            : index - 1
          : event.key === 'Home'
            ? 0
            : event.key === 'End'
              ? last
              : null;
    if (next === null) return;
    event.preventDefault();
    const target = tabs[next];
    if (!target) return;
    onChange(target.value);
    list.current
      ?.querySelector<HTMLElement>(`#${CSS.escape(tabId(idBase, target.value))}`)
      ?.focus();
  }

  return (
    <div
      ref={list}
      role="tablist"
      aria-label={label}
      className={cx(styles.list, styles[variant], className)}
    >
      {tabs.map((tab) => {
        const selected = tab.value === value;
        return (
          <button
            key={tab.value}
            type="button"
            role="tab"
            id={tabId(idBase, tab.value)}
            aria-selected={selected}
            aria-controls={panelId(idBase, tab.value)}
            aria-label={variant === 'icons' ? tab.label : undefined}
            title={variant === 'icons' ? tab.label : undefined}
            tabIndex={selected ? 0 : -1}
            className={cx(styles.tab, selected && styles.selected)}
            onClick={() => {
              onChange(tab.value);
            }}
            onKeyDown={onKeyDown}
          >
            {tab.icon && <Icon icon={tab.icon} />}
            {variant === 'capsule' && tab.label}
          </button>
        );
      })}
    </div>
  );
}

export interface TabPanelProps {
  idBase: string;
  value: string;
  children: ReactNode;
  className?: string;
}

/** The content of the selected tab, labelled by it. Render only the selected one. */
export function TabPanel({ idBase, value, children, className }: TabPanelProps) {
  return (
    <div
      role="tabpanel"
      id={panelId(idBase, value)}
      aria-labelledby={tabId(idBase, value)}
      className={className}
    >
      {children}
    </div>
  );
}
