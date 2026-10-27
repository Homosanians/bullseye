import { ChevronDown } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import { Checkbox } from './Checkbox';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './CheckboxTree.module.css';

export interface CheckboxTreeItem {
  id: string;
  label: ReactNode;
  /**
   * The label in words, on the checkbox as its tooltip: a label that is cut short with an
   * ellipsis (`Truncate`) can still be read in full. Also names the fold button.
   */
  title?: string;
  /** The checkbox's name when the label alone does not say enough ("Motion, Camera"). */
  ariaLabel?: string;
  /** After the label: an `InfoTip`. */
  after?: ReactNode;
  /** Options that only mean something while this one is on ("Playback" → "Playback download"). */
  children?: readonly CheckboxTreeItem[];
  /**
   * The children fold under a chevron at the right of the row, open or folded at first. A
   * folded parent still shows, by its own box, whether some or all of them are ticked.
   */
  fold?: 'open' | 'folded';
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
  /**
   * A mixed parent's click ticks all its children (a filter: "all of Camera"). By default it
   * clears them, which is the safe way for a set of permissions.
   */
  mixedTicksAll?: boolean;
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
 * whose children are only partly checked shows the mixed state. A parent with `fold` folds its
 * children under a chevron.
 */
export function CheckboxTree({
  label,
  items,
  checked,
  onChange,
  tickParents = false,
  mixedTicksAll = false,
}: CheckboxTreeProps) {
  // Each parent folds as its `fold` said when it first appeared (items can arrive after the tree
  // does); after that only the person's own clicks change it.
  const [folded, setFolded] = useState<ReadonlyMap<string, boolean>>(() => foldsOf(items));
  const unseen = collect(items).filter((item) => item.fold !== undefined && !folded.has(item.id));
  if (unseen.length > 0) setFolded(new Map([...folded, ...foldsOf(unseen)]));

  function toggle(item: CheckboxTreeItem, on: boolean, mixed: boolean) {
    const next = new Set(checked);
    if (on || (mixed && mixedTicksAll)) {
      // A mixed parent's click ticks all of it, where asked (the checkbox would clear it otherwise).
      for (const id of mixed ? ids(item) : [item.id]) next.add(id);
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
          const mixed = on && some && !all;
          const foldable = item.fold !== undefined && children.length > 0;
          const open = !foldable || !(folded.get(item.id) ?? item.fold === 'folded');
          const name = item.title ?? (typeof item.label === 'string' ? item.label : '');
          return (
            <li key={item.id}>
              <div className={styles.row}>
                <Checkbox
                  className={styles.box}
                  label={item.label}
                  title={item.title}
                  aria-label={item.ariaLabel}
                  after={item.after}
                  checked={on}
                  disabled={!parentOn && !tickParents}
                  indeterminate={mixed}
                  onChange={(event) => {
                    toggle(item, event.target.checked, mixed);
                  }}
                />
                {foldable && (
                  <button
                    type="button"
                    className={styles.fold}
                    aria-expanded={open}
                    aria-label={open ? `Fold ${name}` : `Unfold ${name}`}
                    title={open ? `Fold ${name}` : `Unfold ${name}`}
                    onClick={() => {
                      setFolded((was) => new Map([...was, [item.id, open]]));
                    }}
                  >
                    <Icon
                      icon={ChevronDown}
                      size="sm"
                      className={cx(styles.chevron, open && styles.chevronOpen)}
                    />
                  </button>
                )}
              </div>
              {children.length > 0 && open && render(children, parentOn && on)}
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

/** Whether each item with a `fold` starts folded. */
function foldsOf(list: readonly CheckboxTreeItem[]): Map<string, boolean> {
  return new Map(
    collect(list)
      .filter((item) => item.fold !== undefined)
      .map((item) => [item.id, item.fold === 'folded']),
  );
}

function collect(list: readonly CheckboxTreeItem[]): CheckboxTreeItem[] {
  return list.flatMap((item) => [item, ...collect(item.children ?? [])]);
}
