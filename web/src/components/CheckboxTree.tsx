import { ChevronDown } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import { Checkbox } from './Checkbox';
import { cx } from './cx';
import { Icon } from './Icon';
import { InfoTip } from './InfoTip';
import styles from './CheckboxTree.module.css';
import { Count } from './TitleCount';

export interface CheckboxTreeItem {
  id: string;
  label: ReactNode;
  /** Before the label: a kind's glyph (`KindGlyphSlot`). Decorative; the label names the row. */
  icon?: ReactNode;
  /**
   * The label in words, on the checkbox as its tooltip: a label that is cut short with an
   * ellipsis (`Truncate`) can still be read in full. Also names the fold button.
   */
  title?: string;
  /** The checkbox's name when the label alone does not say enough ("Motion, Camera"). */
  ariaLabel?: string;
  /** After the label: an `InfoTip`. */
  after?: ReactNode;
  /**
   * How many items ticking it shows (a filter column's "Online 8"): a number at the right of the
   * row, in its own column, and said in the box's name ("Online (8)"). The label is cut short
   * before the count is.
   */
  count?: number;
  /**
   * At the row's end, outside its label (a press does not tick the box): a small control of the
   * row's own (a camera's "Whole picture ▾"). Keep it to one short word or two.
   */
  trailing?: ReactNode;
  /** Under the row, indented as its children are: what its `trailing` control opens. */
  below?: ReactNode;
  /**
   * The row's box is shown but cannot be changed (the last channel a subscription keeps); its
   * `title` may say why.
   */
  disabled?: boolean;
  /** Options that only mean something while this one is on ("Playback" → "Playback download"). */
  children?: readonly CheckboxTreeItem[];
  /**
   * The children fold under a chevron at the right of the row, open or folded at first. A
   * folded parent still shows, by its own box, whether some or all of them are ticked.
   */
  fold?: 'open' | 'folded';
  /** Data attributes of the row (`{ 'setting-path': … }` gives `data-setting-path`), so a page can find it. */
  data?: Readonly<Record<string, string>>;
}

/**
 * A further column of boxes at the right of every row (Alert, beside the tree's own Detect). It has
 * a set of its own: a leaf is ticked by its id; a parent's box is derived, ticked when all its
 * children are, mixed when some are, and its click ticks or clears them all.
 */
export interface CheckboxTreeColumn {
  key: string;
  /** The column's header, and the first word of each box's name: "Alert Motion", "Alert all Camera alarms". */
  label: string;
  /**
   * The header's words in a table (`nameHeading`), where a column is one box wide: one short word
   * ("Keep" for "Keep footage"). The boxes and the (i) keep `label` as their name.
   */
  short?: string;
  /** A one-line (i) on the header. */
  tip?: string;
  checked: ReadonlySet<string>;
  onChange: (checked: Set<string>) => void;
  /** Marks every box of the column as refused (a setting's error). */
  invalid?: boolean;
  /** Data attributes of the column's header, as an item's `data`. */
  data?: Readonly<Record<string, string>>;
  /**
   * A header of two words ("Keep footage"): the column is wide enough to hold it and its (i). Not
   * in a table (`nameHeading`), whose columns are one box wide and take `short` instead.
   */
  wide?: boolean;
  /** After the header's label and (i): a setting's mark and reset (`SettingMark`, `SettingResetButton`). */
  headAfter?: ReactNode;
  /** The id of a text that describes every box of the column: its setting's read-out caption. */
  describedBy?: string;
  /**
   * The rows whose box is shown but not changed here: it follows another column (a camera's Keep
   * footage, which its Alert sets). A parent's box is disabled when it says so for the parent.
   */
  disabled?: (item: CheckboxTreeItem) => boolean;
  /**
   * What a row shows in this column instead of a box, or undefined for the box: words or a link
   * ("By rule"), centred in the cell. The row then has no box of this column.
   */
  cell?: (item: CheckboxTreeItem) => ReactNode;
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
  /**
   * Further columns of boxes at the right, each under a header. With columns the tree also shows a
   * header line, `heading` over its own boxes, and each of its own boxes is named
   * `<heading.label> <label>` unless the item names it.
   */
  columns?: readonly CheckboxTreeColumn[];
  heading?: { label: string; tip?: string };
  /**
   * With columns, a table of one header row: this names the rows' column ("Type"), first, and the
   * tree's own boxes leave the front of the row for a column of their own after the name, under
   * `heading`, as the further columns' boxes are. The name stays the label of its row's box.
   */
  nameHeading?: string;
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
  columns = [],
  heading,
  nameHeading,
}: CheckboxTreeProps) {
  // A table (`nameHeading`) has its header row even with its own boxes alone (Settings › Events, Detect only).
  const grid = columns.length > 0 || nameHeading !== undefined;
  // A table: the name first, every box in a column under its header.
  const table = grid && nameHeading !== undefined;
  const treeId = useId();
  const boxIdOf = (item: CheckboxTreeItem) =>
    `${treeId}-${item.id.replace(/[^A-Za-z0-9_-]/g, '-')}`;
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

  function columnBox(column: CheckboxTreeColumn, item: CheckboxTreeItem, name: string) {
    const own = column.cell?.(item);
    if (own !== undefined) {
      return (
        <span
          key={column.key}
          className={cx(styles.cell, column.wide && styles.cellWide, styles.treeCellText)}
        >
          {own}
        </span>
      );
    }
    const leaves = leavesOf(item);
    const ticked = leaves.filter((id) => column.checked.has(id)).length;
    const all = ticked === leaves.length;
    const locked = column.disabled?.(item) ?? false;
    return (
      <span key={column.key} className={cx(styles.cell, column.wide && styles.cellWide)}>
        <Checkbox
          className={styles.cellBox}
          label={null}
          aria-label={
            (item.children ?? []).length > 0
              ? `${column.label} all ${name}`
              : `${column.label} ${name}`
          }
          checked={all}
          indeterminate={ticked > 0 && !all}
          disabled={locked}
          describedBy={column.describedBy}
          // A box not changed here is not marked: the refusal is for the boxes that change it.
          invalid={column.invalid === true && !locked}
          onChange={() => {
            const next = new Set(column.checked);
            for (const id of leaves) {
              if (all) next.delete(id);
              else next.add(id);
            }
            column.onChange(next);
          }}
        />
      </span>
    );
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
          const data = dataOf(item.data);
          const counted = item.count === undefined ? name : `${name} (${String(item.count)})`;
          // An item's own name says its count as the label would ("Person, Camera analytics (3)").
          const ownName =
            (item.ariaLabel !== undefined && item.count !== undefined
              ? `${item.ariaLabel} (${String(item.count)})`
              : item.ariaLabel) ??
            (grid && heading
              ? `${heading.label} ${counted}`
              : item.count === undefined
                ? undefined
                : counted);
          const ownBox = (
            <Checkbox
              className={table ? styles.cellBox : styles.box}
              label={
                table ? null : item.icon === undefined ? (
                  item.label
                ) : (
                  <span className={styles.treeIconLabel}>
                    {item.icon}
                    {item.label}
                  </span>
                )
              }
              title={item.title}
              aria-label={ownName}
              after={table ? undefined : item.after}
              checked={on}
              disabled={item.disabled === true || (!parentOn && !tickParents)}
              indeterminate={mixed}
              {...(table ? { id: boxIdOf(item) } : {})}
              onChange={(event) => {
                toggle(item, event.target.checked, mixed);
              }}
            />
          );
          const foldButton = foldable && (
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
          );
          return (
            <li key={item.id}>
              <div
                className={cx(styles.row, grid && styles.gridRow, table && styles.treeTableRow)}
                {...data}
              >
                {table ? (
                  // The name labels the row's box, which sits in the Detect column. A group's fold
                  // chevron leads it (a tree's twisty) and its (i) follows the words on their line.
                  <span className={styles.treeName}>
                    {foldButton}
                    {item.icon}
                    <label
                      htmlFor={boxIdOf(item)}
                      className={styles.treeNameLabel}
                      title={name || undefined}
                    >
                      {item.label}
                    </label>
                    {item.after}
                  </span>
                ) : (
                  <>
                    {ownBox}
                    {item.count !== undefined && (
                      <Count count={item.count} className={styles.rowCount} aria-hidden />
                    )}
                    {item.trailing !== undefined && (
                      <span className={styles.trailing}>{item.trailing}</span>
                    )}
                    {foldButton}
                  </>
                )}
                {grid && !table && !foldable && (
                  <span className={styles.foldSpace} aria-hidden="true" />
                )}
                {table && <span className={styles.cell}>{ownBox}</span>}
                {columns.map((column) => columnBox(column, item, name))}
              </div>
              {item.below !== undefined && <div className={styles.below}>{item.below}</div>}
              {children.length > 0 && open && render(children, parentOn && on)}
            </li>
          );
        })}
      </ul>
    );
  }

  return (
    <div
      role="group"
      aria-label={label}
      className={cx(styles.tree, grid && styles.grid, table && styles.treeTable)}
    >
      {grid && (
        <div className={cx(styles.head, table && styles.treeTableHead)}>
          <span className={styles.headMain}>
            {table ? (
              <HeadLabel label={nameHeading} />
            ) : (
              heading && <HeadLabel label={heading.label} tip={heading.tip} />
            )}
          </span>
          {!table && <span className={styles.foldSpace} aria-hidden="true" />}
          {table && (
            <span className={styles.cell}>
              {heading && <HeadLabel label={heading.label} tip={heading.tip} />}
            </span>
          )}
          {columns.map((column) => (
            <span
              key={column.key}
              className={cx(styles.cell, column.wide && styles.cellWide)}
              {...dataOf(column.data)}
            >
              <HeadLabel
                label={column.label}
                short={table ? column.short : undefined}
                tip={column.tip}
                after={column.headAfter}
              />
            </span>
          ))}
        </div>
      )}
      {render(items, true)}
    </div>
  );
}

const dataOf = (data: Readonly<Record<string, string>> | undefined) =>
  Object.fromEntries(Object.entries(data ?? {}).map(([key, value]) => [`data-${key}`, value]));

function HeadLabel({
  label,
  short,
  tip,
  after,
}: {
  label: string;
  short?: string;
  tip?: string;
  after?: ReactNode;
}) {
  const id = useId();
  return (
    <span className={styles.headLabel}>
      <span id={`${id}-label`} title={short === undefined ? undefined : label}>
        {short ?? label}
      </span>
      {tip !== undefined && (
        <InfoTip about={label} placement="bottom">
          {tip}
        </InfoTip>
      )}
      {after}
    </span>
  );
}

/** The ids of an item's leaves: itself when it has no children. */
function leavesOf(item: CheckboxTreeItem): string[] {
  const children = item.children ?? [];
  return children.length === 0 ? [item.id] : children.flatMap(leavesOf);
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
