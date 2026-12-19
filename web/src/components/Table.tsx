import { ArrowDown, ArrowUp, ChevronDown } from 'lucide-react';
import {
  memo,
  type CSSProperties,
  useCallback,
  useEffect,
  useId,
  useRef,
  type KeyboardEvent,
  type MouseEvent,
  type ReactNode,
} from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from './cx';
import { Icon } from './Icon';
import { InfoTip } from './InfoTip';
import styles from './Table.module.css';

export type SortDirection = 'ascending' | 'descending';

export interface SortState {
  key: string;
  direction: SortDirection;
}

export interface TableColumn<Row> {
  key: string;
  /** Header text. Always present for assistive technology, even when hidden. */
  header: string;
  /** The header's full words for assistive technology, where the visible one is short ("Resolution"). */
  fullHeader?: string;
  hideHeader?: boolean;
  /** An (i) tip after the header's words: what the column holds, or what its choice costs. */
  info?: ReactNode;
  /**
   * The column group it belongs to ("Recording"): neighbouring columns of one group share a header
   * cell above theirs. A table with no group has no such row.
   */
  group?: string;
  /** `dot`: the 24 px status column (24 unless it sets a width). `type`: the 60 px glyph column. */
  kind?: 'text' | 'dot' | 'type';
  /** Layout width in px. Column widths follow the view, so they are not tokens. */
  width?: number;
  /** The least width, in px, of a column that has no width of its own (a text column wants more). */
  minWidth?: number;
  /**
   * The cell's words may take two lines (a state in words, in a column with little room); beyond
   * two they give way to an ellipsis, so the screen puts the whole in a title. Rows grow to fit.
   */
  wrap?: boolean;
  sortable?: boolean;
  render: (row: Row) => ReactNode;
  /**
   * Of the selection column: a control drawn after the row's button, in the same cell (a button
   * cannot hold a button). Clicks on it do not select the row.
   */
  accessory?: (row: Row) => ReactNode;
}

export interface TableProps<Row> {
  /** Names the table for assistive technology. */
  label: string;
  columns: readonly TableColumn<Row>[];
  rows: readonly Row[];
  rowKey: (row: Row) => string;
  /**
   * Makes rows selectable. The cell of this column holds a real toggle button, so a
   * row is selected with Enter or Space and the up and down arrows move between rows.
   * A click anywhere else on the row does the same for the pointer. The state is the
   * button's `aria-pressed`: a row of a plain table has no selected state to announce.
   */
  selection?: {
    columnKey: string;
    selectedKey: string | null;
    onSelect: (key: string) => void;
  };
  /**
   * Makes rows open onto a details row. The first column gets a chevron button before its content
   * (`aria-expanded`); the open row is followed by one full-width row holding `render(row)`, which
   * scrolls in its own box when it is wider than the table. Absent: a plain table.
   */
  expansion?: {
    openKey: string | null;
    onToggle: (key: string) => void;
    render: (row: Row) => ReactNode;
    /** Names the row in the chevron's name ("Show details for …"). Default: the first column's text if it is a string, else the row key. */
    label?: (row: Row) => string;
    /**
     * The details stay as wide as the table's visible box and do not scroll sideways with a table
     * wider than its box (a camera's flow paths under a wide figures table). Default: they span
     * the whole table.
     */
    fitVisible?: boolean;
  };
  /**
   * The first column stays in view while a table wider than its box scrolls sideways (the row's
   * name and its own action: Storage per camera). Its cells take the row's background, hover and
   * selection included, so the scrolled cells pass under them. Default: it scrolls with the rest.
   */
  stickyFirstColumn?: boolean;
  sort?: SortState | null;
  /** Called with the column key when a sortable header is activated. */
  onSort?: (key: string) => void;
  /** Shown in place of the rows when there are none. */
  empty?: ReactNode;
  className?: string;
}

/** Neighbouring columns of one group, for the header row above the columns'; none when no column has a group. */
function groupRuns<Row>(
  columns: readonly TableColumn<Row>[],
): { key: string; group: string | undefined; span: number }[] {
  if (!columns.some((column) => column.group !== undefined)) return [];
  const runs: { key: string; group: string | undefined; span: number }[] = [];
  for (const column of columns) {
    const last = runs[runs.length - 1];
    if (last && last.group === column.group) last.span += 1;
    else runs.push({ key: column.key, group: column.group, span: 1 });
  }
  return runs;
}

function moveRowFocus(event: KeyboardEvent<HTMLButtonElement>) {
  if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
  const body = event.currentTarget.closest('tbody');
  if (!body) return;

  const buttons = Array.from(body.querySelectorAll<HTMLButtonElement>('button[data-row-select]'));
  const index = buttons.indexOf(event.currentTarget);
  const next = buttons[event.key === 'ArrowDown' ? index + 1 : index - 1];
  if (!next) return;

  event.preventDefault();
  next.focus();
}

/** True for a click on the row itself: not on a control in it, and not the end of a text selection. */
function isPlainRowClick(event: MouseEvent<HTMLTableRowElement>): boolean {
  // A tip is no control, but it lies over the row (in the cell, or fixed over the page): a click
  // in it, or on its text, is not a click on the row.
  if (
    event.target instanceof Element &&
    event.target.closest('button, a, input, select, [role="tooltip"]')
  ) {
    return false;
  }
  const selection = window.getSelection();
  return !selection || selection.isCollapsed || !event.currentTarget.contains(selection.anchorNode);
}

interface BodyRowProps<Row> {
  row: Row;
  rowId: string;
  columns: readonly TableColumn<Row>[];
  /** The column whose cell holds the row's toggle button; null for a plain table. */
  selectColumn: string | null;
  selected: boolean | undefined;
  /** Stable for the table's life: it calls the latest `selection.onSelect`. */
  onSelect: (key: string) => void;
  /** Set for a table whose rows open; `details` is the open row's content, absent while closed. */
  expandable?: boolean;
  open?: boolean;
  detailsId?: string;
  /** The chevron's whole name ("Show details for Gate"), in the user's language. */
  chevronName?: string;
  details?: ReactNode;
  /** Stable for the table's life, like `onSelect`. */
  onToggle?: (key: string) => void;
  /** The first cell stays in view while the table scrolls sideways (`stickyFirstColumn`). */
  stickyFirst?: boolean;
}

function BodyRowView<Row>({
  row,
  rowId,
  columns,
  selectColumn,
  selected,
  onSelect,
  expandable = false,
  open = false,
  detailsId,
  chevronName,
  details,
  onToggle,
  stickyFirst = false,
}: BodyRowProps<Row>) {
  const selectable = selectColumn !== null;
  // A cell of words alone carries them whole as its title: a narrow column cuts them.
  const wordsOf = (content: ReactNode) => (typeof content === 'string' ? content : undefined);
  const selectButton = (content: ReactNode) => (
    <button
      type="button"
      data-row-select=""
      aria-pressed={selected}
      className={styles.rowButton}
      title={wordsOf(content)}
      onClick={() => {
        onSelect(rowId);
      }}
      onKeyDown={moveRowFocus}
    >
      {content}
    </button>
  );
  const cellContent = (column: TableColumn<Row>) =>
    selectColumn === column.key ? (
      column.accessory ? (
        <div className={styles.rowCell}>
          {selectButton(column.render(row))}
          {column.accessory(row)}
        </div>
      ) : (
        selectButton(column.render(row))
      )
    ) : column.wrap ? (
      <span className={styles.clamp} title={wordsOf(column.render(row))}>
        {column.render(row)}
      </span>
    ) : (
      column.render(row)
    );
  return (
    <>
      {/* The row click is a pointer shortcut only; the button in the row is the control. */}
      <tr
        className={cx(selectable && styles.selectable, selected && styles.selected)}
        onClick={
          selectable
            ? (event) => {
                if (isPlainRowClick(event)) onSelect(rowId);
              }
            : undefined
        }
      >
        {columns.map((column, index) => (
          <td
            key={column.key}
            className={cx(
              column.kind === 'dot' && styles.dotCell,
              column.kind === 'type' && styles.typeCell,
              column.wrap && styles.wrapCell,
              expandable && index === 0 && styles.expandTd,
              stickyFirst && index === 0 && styles.stickyCell,
            )}
            title={
              column.wrap || selectColumn === column.key ? undefined : wordsOf(column.render(row))
            }
          >
            {expandable && index === 0 ? (
              <div className={styles.expandCell}>
                <button
                  type="button"
                  className={cx(styles.chevron, open && styles.chevronOpen)}
                  aria-expanded={open}
                  aria-controls={open ? detailsId : undefined}
                  aria-label={chevronName}
                  onClick={() => {
                    onToggle?.(rowId);
                  }}
                >
                  <Icon icon={ChevronDown} size="sm" />
                </button>
                <div className={styles.expandContent}>{cellContent(column)}</div>
              </div>
            ) : (
              cellContent(column)
            )}
          </td>
        ))}
      </tr>
      {open && (
        <tr id={detailsId} className={styles.detailsRow}>
          <td colSpan={columns.length} className={styles.details}>
            <div className={styles.detailsBox}>{details}</div>
          </td>
        </tr>
      )}
    </>
  );
}

/**
 * A body row is drawn again only when its row object, its selection or the columns change, so a
 * screen that refreshes its list and keeps the objects of unchanged rows (see the Devices
 * screen's `reconcile`) does not draw those rows again. Columns must be stable (memoised).
 */
const BodyRow = memo(BodyRowView) as typeof BodyRowView;

/**
 * In development, says so when a table gets new columns with the same keys on three renders in a
 * row: the screen forgot to memoise them, and every row is drawn again each time.
 */
function useUnstableColumnsWarning(label: string, columns: readonly { key: string }[]) {
  const last = useRef({ columns, keys: '', streak: 0, said: false });
  useEffect(() => {
    if (!import.meta.env.DEV) return;
    const keys = columns.map((column) => column.key).join(',');
    const was = last.current;
    const streak = was.columns !== columns && was.keys === keys ? was.streak + 1 : 0;
    if (streak >= 3 && !was.said) {
      console.error(
        `Table "${label}": its columns are new on every render. Memoise them (useMemo or a constant), or every row is drawn again.`,
      );
      was.said = true;
    }
    last.current = { columns, keys, streak, said: was.said };
  });
}

/** The least width, in px, of a column that has no width of its own (the table is fixed-layout). */
const AUTO_COLUMN_MIN = 96;

/** A status column's width when it sets none: a share of the spare width would push the next column mid-table. */
const DOT_COLUMN = 24;

function widthOf<Row>(column: TableColumn<Row>): number | undefined {
  return column.width ?? (column.kind === 'dot' ? DOT_COLUMN : undefined);
}

/** The chevron's 44 px button and the gap after it, added to the first column of a table whose rows open. */
const CHEVRON_SPACE = 48;

export function Table<Row>({
  label,
  columns,
  rows,
  rowKey,
  selection,
  expansion,
  stickyFirstColumn = false,
  sort = null,
  onSort,
  empty,
  className,
}: TableProps<Row>) {
  const { t } = useTranslation('core');
  // The rows get one function for the table's life, which calls the latest onSelect: a screen's
  // new function on each render must not draw every row again.
  const onSelect = useRef(selection?.onSelect);
  useEffect(() => {
    onSelect.current = selection?.onSelect;
  });
  const select = useCallback((key: string) => {
    onSelect.current?.(key);
  }, []);
  const onToggleRef = useRef(expansion?.onToggle);
  useEffect(() => {
    onToggleRef.current = expansion?.onToggle;
  });
  const toggle = useCallback((key: string) => {
    onToggleRef.current?.(key);
  }, []);
  const detailsPrefix = useId();
  const groups = groupRuns(columns);
  useUnstableColumnsWarning(label, columns);
  const fitVisible = expansion?.fitVisible === true;
  const scrollRef = useRef<HTMLDivElement>(null);
  // The visible box's width, for details that keep to it (`fitVisible`).
  useEffect(() => {
    const box = scrollRef.current;
    if (!fitVisible || !box || typeof ResizeObserver === 'undefined') return;
    const measure = () => {
      box.style.setProperty('--table-visible', `${String(box.clientWidth)}px`);
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(box);
    return () => {
      observer.disconnect();
    };
  }, [fitVisible]);
  // The table never squeezes a column to nothing: below this width it scrolls inside its box.
  const minWidth =
    columns.reduce(
      (sum, column) => sum + (widthOf(column) ?? column.minWidth ?? AUTO_COLUMN_MIN),
      0,
    ) + (expansion ? CHEVRON_SPACE : 0);

  const sortButton = (
    key: string,
    header: string,
    fullHeader: string | undefined,
    direction: SortDirection | null,
  ) => (
    <button
      type="button"
      className={cx(styles.sortButton, direction && styles.sorted)}
      aria-label={fullHeader}
      onClick={() => onSort?.(key)}
    >
      {header}
      <Icon icon={direction === 'ascending' ? ArrowUp : ArrowDown} size="sm" />
    </button>
  );

  return (
    <div
      ref={scrollRef}
      className={cx(
        styles.scroll,
        expansion && styles.scrollExpandable,
        fitVisible && styles.fitVisible,
      )}
    >
      <table
        aria-label={label}
        className={cx(styles.table, className)}
        style={{ '--table-min': `${String(minWidth)}px` } as CSSProperties}
      >
        <colgroup>
          {columns.map((column, index) => {
            const width = widthOf(column);
            return (
              <col
                key={column.key}
                style={
                  width
                    ? { width: width + (expansion && index === 0 ? CHEVRON_SPACE : 0) }
                    : undefined
                }
              />
            );
          })}
        </colgroup>
        <thead>
          {groups.length > 0 && (
            <tr className={styles.groupRow}>
              {groups.map((run, index) =>
                run.group === undefined ? (
                  <td
                    key={run.key}
                    colSpan={run.span}
                    className={stickyFirstColumn && index === 0 ? styles.stickyCell : undefined}
                  />
                ) : (
                  <th
                    key={run.key}
                    scope="colgroup"
                    colSpan={run.span}
                    className={stickyFirstColumn && index === 0 ? styles.stickyCell : undefined}
                  >
                    {run.group}
                  </th>
                ),
              )}
            </tr>
          )}
          <tr>
            {columns.map((column, index) => {
              const direction = sort?.key === column.key ? sort.direction : null;
              return (
                <th
                  key={column.key}
                  scope="col"
                  aria-sort={column.sortable ? (direction ?? 'none') : undefined}
                  aria-label={column.fullHeader}
                  title={column.hideHeader ? undefined : (column.fullHeader ?? column.header)}
                  className={cx(
                    column.kind === 'dot' && styles.dotCell,
                    stickyFirstColumn && index === 0 && styles.stickyCell,
                    !column.sortable &&
                      !column.hideHeader &&
                      column.info !== undefined &&
                      styles.infoHead,
                  )}
                >
                  {column.sortable && column.info === undefined ? (
                    sortButton(column.key, column.header, column.fullHeader, direction)
                  ) : column.sortable ? (
                    <span className={styles.headWithInfo}>
                      {sortButton(column.key, column.header, column.fullHeader, direction)}
                      <InfoTip about={column.header} placement="bottom" align="start">
                        {column.info}
                      </InfoTip>
                    </span>
                  ) : column.hideHeader ? (
                    <span className="sr-only">{column.header}</span>
                  ) : column.info !== undefined ? (
                    <span className={styles.headWithInfo}>
                      <span className={styles.headText}>{column.header}</span>
                      <InfoTip about={column.header} placement="bottom" align="start">
                        {column.info}
                      </InfoTip>
                    </span>
                  ) : (
                    column.header
                  )}
                </th>
              );
            })}
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => {
            const key = rowKey(row);
            const first = expansion && !expansion.label ? columns[0]?.render(row) : undefined;
            const chevronName = expansion
              ? t('table.showDetails', {
                  row: expansion.label?.(row) ?? (typeof first === 'string' ? first : key),
                })
              : undefined;
            return (
              <BodyRow
                key={key}
                row={row}
                rowId={key}
                columns={columns}
                selectColumn={selection?.columnKey ?? null}
                selected={selection ? selection.selectedKey === key : undefined}
                onSelect={select}
                expandable={expansion !== undefined}
                open={expansion?.openKey === key}
                detailsId={
                  expansion ? `${detailsPrefix}-details-${encodeURIComponent(key)}` : undefined
                }
                details={expansion?.openKey === key ? expansion.render(row) : undefined}
                chevronName={chevronName}
                onToggle={toggle}
                stickyFirst={stickyFirstColumn}
              />
            );
          })}
          {rows.length === 0 && empty !== undefined && empty !== null && (
            <tr>
              <td colSpan={columns.length} className={styles.empty}>
                {empty}
              </td>
            </tr>
          )}
        </tbody>
      </table>
    </div>
  );
}
