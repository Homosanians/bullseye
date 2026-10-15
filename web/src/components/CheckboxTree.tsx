import type { ReactNode } from 'react';
import { Checkbox } from './Checkbox';
import styles from './CheckboxTree.module.css';

export interface CheckboxTreeItem {
  id: string;
  label: string;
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
}

function ids(item: CheckboxTreeItem): string[] {
  return [item.id, ...(item.children ?? []).flatMap(ids)];
}

/**
 * Nested checkboxes: a parent with its dependent options indented under it. A child can be
 * checked only while its parent is (it is disabled otherwise); clearing a parent clears its
 * children. A parent whose children are only partly checked shows the mixed state.
 */
export function CheckboxTree({ label, items, checked, onChange }: CheckboxTreeProps) {
  function toggle(item: CheckboxTreeItem, on: boolean) {
    const next = new Set(checked);
    if (on) next.add(item.id);
    else for (const id of ids(item)) next.delete(id);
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
                disabled={!parentOn}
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
