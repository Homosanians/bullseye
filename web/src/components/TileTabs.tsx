import type { LucideIcon } from 'lucide-react';
import { useRef, type KeyboardEvent } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './TileTabs.module.css';

export interface TileTab<Value extends string> {
  value: Value;
  label: string;
  icon: LucideIcon;
  /** Id of the panel this tab shows, when the caller renders one. */
  panelId?: string;
}

export interface TileTabsProps<Value extends string> {
  /** Names the tab list for assistive technology. */
  label: string;
  tabs: readonly TileTab<Value>[];
  value: Value;
  onChange: (value: Value) => void;
  /** 12 px captions, as in the rule builder's Action card. */
  smallCaptions?: boolean;
  className?: string;
}

/**
 * The rule builder's tiles: equal 64 px tiles, one selected. A tab list with
 * roving focus: Tab reaches the selected tile, arrows, Home and End move the selection.
 */
export function TileTabs<Value extends string>({
  label,
  tabs,
  value,
  onChange,
  smallCaptions = false,
  className,
}: TileTabsProps<Value>) {
  const buttons = useRef(new Map<Value, HTMLButtonElement>());

  function onKeyDown(event: KeyboardEvent<HTMLButtonElement>, index: number) {
    const last = tabs.length - 1;
    const target =
      event.key === 'ArrowRight' || event.key === 'ArrowDown'
        ? index === last
          ? 0
          : index + 1
        : event.key === 'ArrowLeft' || event.key === 'ArrowUp'
          ? index === 0
            ? last
            : index - 1
          : event.key === 'Home'
            ? 0
            : event.key === 'End'
              ? last
              : null;
    const next = target === null ? undefined : tabs[target];
    if (!next) return;

    event.preventDefault();
    onChange(next.value);
    buttons.current.get(next.value)?.focus();
  }

  return (
    <div role="tablist" aria-label={label} className={cx(styles.tiles, className)}>
      {tabs.map((tab, index) => {
        const selected = tab.value === value;
        return (
          <button
            key={tab.value}
            ref={(element) => {
              if (element) buttons.current.set(tab.value, element);
              else buttons.current.delete(tab.value);
            }}
            type="button"
            role="tab"
            aria-selected={selected}
            aria-controls={tab.panelId}
            tabIndex={selected ? 0 : -1}
            className={cx(styles.tile, selected && styles.selected, smallCaptions && styles.small)}
            onClick={() => {
              onChange(tab.value);
            }}
            onKeyDown={(event) => {
              onKeyDown(event, index);
            }}
          >
            <Icon icon={tab.icon} className={styles.icon} />
            {tab.label}
          </button>
        );
      })}
    </div>
  );
}
