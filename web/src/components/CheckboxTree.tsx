import type { ReactNode } from 'react';
import { Checkbox } from './Checkbox';
import styles from './CheckboxTree.module.css';

export interface CheckboxTreeItem {
  id: string;
  label: ReactNode;
  /** After the label: an `InfoTip`. */
  after?: ReactNode;
  /** Options that only mean something while this one is on ("Playback" → "Playback download"). */
  children?: readonly CheckboxTreeItem[];
}

export interface CheckboxTreeProps {
  /** Names the group. */
  label: string;
  items: readonly CheckboxTreeItem[];
  /** The ids that are checked. */
  checked: ReadonlySet<string>;
  onChange: (checked: Set<string>) => void;
  /**
   * Any box may be ticked at any time, and ticking one ticks the boxes above it, so the set stays
   * closed. By default a child is disabled while its parent is clear.
   */
  tickParents?: boolean;
}

function ids(item: CheckboxTreeItem): string[] {
  return [item.id, ...(item.children ?? []).flatMap(ids)];
}

/** The ids above an item, nearest first; empty for a top item or an id that is not there. */
function ancestors(list: readonly CheckboxTreeItem[], id: string): string[] {
  for (const item of list) {
    const children = item.children ?? [];
    if (children.some((child) => child.id === id)) return [item.id];
    const inside = ancestors(children, id);
    if (inside.length > 0) return [...inside, item.id];
  }
  return [];
}

/**
 * Nested checkboxes: a parent with its dependent options indented under it. A child can be
 * checked only while its parent is (it is disabled otherwise); clearing a parent clears its
 * children. With `tickParents` a child can be ticked first, and ticks its parents. A parent
 * whose children are only partly checked shows the mixed state.
 */
export function CheckboxTree({
  label,
  items,
  checked,
  onChange,
  tickParents = false,
}: CheckboxTreeProps) {
  function toggle(item: CheckboxTreeItem, on: boolean) {
    const next = new Set(checked);
    if (on) {
      next.add(item.id);
      if (tickParents) for (const id of ancestors(items, item.id)) next.add(id);
    } else {
      for (const id of ids(item)) next.delete(id);
    }
    onChange(next);
  }

  function render(list: readonly CheckboxTreeItem[], parentOn: boolean): ReactNode {
    return (
      <ul className={styles.list}>
        {list.map((item) => {
          const on = checked.has(item.id);
          const children = item.children ?? [];
          const some = children.some((child) => checked.has(child.id));
          const all = children.length > 0 && children.every((child) => checked.has(child.id));
          return (
            <li key={item.id}>
              <Checkbox
                label={item.label}
                after={item.after}
                checked={on}
                disabled={!parentOn && !tickParents}
                indeterminate={on && some && !all}
                onChange={(event) => {
                  toggle(item, event.target.checked);
                }}
              />
              {children.length > 0 && render(children, parentOn && on)}
            </li>
          );
        })}
      </ul>
    );
  }

  return (
    <div role="group" aria-label={label} className={styles.tree}>
      {render(items, true)}
    </div>
  );
}
