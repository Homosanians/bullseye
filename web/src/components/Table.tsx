import { ArrowDown, ArrowUp } from 'lucide-react';
import type { KeyboardEvent, MouseEvent, ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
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
  hideHeader?: boolean;
  /** `dot`: the 24 px status column. `type`: the 60 px glyph column. */
  kind?: 'text' | 'dot' | 'type';
  /** Layout width in px. Column widths follow the view, so they are not tokens. */
  width?: number;
  sortable?: boolean;
  render: (row: Row) => ReactNode;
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
  sort?: SortState | null;
  /** Called with the column key when a sortable header is activated. */
  onSort?: (key: string) => void;
  /** Shown in place of the rows when there are none. */
  empty?: ReactNode;
  className?: string;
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
  if (event.target instanceof Element && event.target.closest('button, a, input, select')) {
    return false;
  }
  const selection = window.getSelection();
  return !selection || selection.isCollapsed || !event.currentTarget.contains(selection.anchorNode);
}

export function Table<Row>({
  label,
  columns,
  rows,
  rowKey,
  selection,
  sort = null,
  onSort,
  empty,
  className,
}: TableProps<Row>) {
  return (
    <table aria-label={label} className={cx(styles.table, className)}>
      <colgroup>
        {columns.map((column) => (
          <col key={column.key} style={column.width ? { width: column.width } : undefined} />
        ))}
      </colgroup>
      <thead>
        <tr>
          {columns.map((column) => {
            const direction = sort?.key === column.key ? sort.direction : null;
            return (
              <th
                key={column.key}
                scope="col"
                aria-sort={column.sortable ? (direction ?? 'none') : undefined}
                className={cx(column.kind === 'dot' && styles.dotCell)}
              >
                {column.sortable ? (
                  <button
                    type="button"
                    className={cx(styles.sortButton, direction && styles.sorted)}
                    onClick={() => onSort?.(column.key)}
                  >
                    {column.header}
                    <Icon icon={direction === 'ascending' ? ArrowUp : ArrowDown} size="sm" />
                  </button>
                ) : column.hideHeader ? (
                  <span className="sr-only">{column.header}</span>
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
          const selected = selection ? selection.selectedKey === key : undefined;
          return (
            // The row click is a pointer shortcut only; the button in the row is the control.

            <tr
              key={key}
              className={cx(selection && styles.selectable, selected && styles.selected)}
              onClick={
                selection &&
                ((event) => {
                  if (isPlainRowClick(event)) selection.onSelect(key);
                })
              }
            >
              {columns.map((column) => (
                <td
                  key={column.key}
                  className={cx(
                    column.kind === 'dot' && styles.dotCell,
                    column.kind === 'type' && styles.typeCell,
                  )}
                >
                  {selection?.columnKey === column.key ? (
                    <button
                      type="button"
                      data-row-select=""
                      aria-pressed={selected}
                      className={styles.rowButton}
                      onClick={() => {
                        selection.onSelect(key);
                      }}
                      onKeyDown={moveRowFocus}
                    >
                      {column.render(row)}
                    </button>
                  ) : (
                    column.render(row)
                  )}
                </td>
              ))}
            </tr>
          );
        })}
        {rows.length === 0 && empty !== undefined && (
          <tr>
            <td colSpan={columns.length} className={styles.empty}>
              {empty}
            </td>
          </tr>
        )}
      </tbody>
    </table>
  );
}
