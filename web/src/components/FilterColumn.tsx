import { PanelLeftClose, PanelLeftOpen } from 'lucide-react';
import { useId, type ReactNode } from 'react';
import { Checkbox } from './Checkbox';
import { Collapsible } from './Collapsible';
import { cx } from './cx';
import { Icon } from './Icon';
import { Truncate } from './Truncate';
import styles from './FilterColumn.module.css';

export interface FilterColumnProps {
  /** Names the region ("Device filters"); its visible heading is "Filters". */
  label: string;
  /** Unfolded (the groups show) or folded to its toggle. */
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** Above the groups: the search and the view switch. */
  top?: ReactNode;
  /** How many filters are set, shown on the folded toggle. */
  activeCount?: number;
  /** Under the groups: "Clear filters". */
  footer?: ReactNode;
  /** `FilterGroup`s. */
  children: ReactNode;
  className?: string;
  /**
   * Shown inside a sheet (a phone's "Sort & filter"): always open, without the fold toggle and
   * the column's width and borders.
   */
  sheet?: boolean;
}

/**
 * The collapsible filter column at the left of a list (devices; later detections and logs): a
 * named region with the heading "Filters", a fold toggle, the search and view switch at the top,
 * then groups of checkboxes with counts under their own headings. Folded it keeps only the
 * toggle, and the list beside it takes the room.
 */
export function FilterColumn({
  label,
  open,
  onOpenChange,
  top,
  activeCount = 0,
  footer,
  children,
  className,
  sheet = false,
}: FilterColumnProps) {
  const contentId = useId();
  return (
    <section
      aria-label={label}
      className={cx(
        styles.column,
        !open && !sheet && styles.folded,
        sheet && styles.sheet,
        className,
      )}
    >
      {!sheet && (
        <div className={styles.head}>
          {open && <h2 className={styles.heading}>Filters</h2>}
          <button
            type="button"
            className={styles.fold}
            aria-expanded={open}
            aria-controls={contentId}
            title={open ? 'Hide filters' : 'Show filters'}
            onClick={() => {
              onOpenChange(!open);
            }}
          >
            <Icon icon={open ? PanelLeftClose : PanelLeftOpen} />
            <span className="sr-only">{open ? 'Hide filters' : 'Show filters'}</span>
            {!open && (
              <span className={styles.foldText} aria-hidden="true">
                Filters
              </span>
            )}
            {!open && activeCount > 0 && (
              <span className={styles.badge} aria-hidden="true">
                {activeCount}
              </span>
            )}
          </button>
          {!open && activeCount > 0 && (
            <span className="sr-only">
              {activeCount === 1 ? '1 filter set' : `${activeCount} filters set`}
            </span>
          )}
        </div>
      )}
      <div id={contentId} hidden={!open && !sheet} className={styles.content}>
        {(open || sheet) && (
          <>
            {top && <div className={styles.top}>{top}</div>}
            {children}
            {footer && <div className={styles.footer}>{footer}</div>}
          </>
        )}
      </div>
    </section>
  );
}

export interface FilterOption {
  value: string;
  label: string;
  /** How many items checking it shows; said in the checkbox's name. */
  count: number;
  checked: boolean;
}

export interface FilterGroupProps {
  title: string;
  options: readonly FilterOption[];
  onToggle: (value: string) => void;
  /** Said when the group has no option (no cameras yet). */
  empty?: string;
  defaultOpen?: boolean;
  /** Above the options, under the heading: a search of a long list ("Search cameras"). */
  top?: ReactNode;
}

/** One group of a filter column: a collapsible heading over checkboxes named "Online (8)". */
export function FilterGroup({
  title,
  options,
  onToggle,
  empty,
  defaultOpen = true,
  top,
}: FilterGroupProps) {
  return (
    <Collapsible title={title} defaultOpen={defaultOpen} className={styles.group}>
      {top && <div className={styles.groupTop}>{top}</div>}
      {options.length === 0 ? (
        empty && <p className={styles.empty}>{empty}</p>
      ) : (
        <ul className={styles.options}>
          {options.map((option) => (
            <li key={option.value}>
              <Checkbox
                label={
                  <span className={styles.optionLabel}>
                    <Truncate>{option.label}</Truncate>{' '}
                    <span className={styles.count}>({option.count})</span>
                  </span>
                }
                checked={option.checked}
                // The focusable element carries the full name, for keyboard users.
                title={option.label}
                onChange={() => {
                  onToggle(option.value);
                }}
              />
            </li>
          ))}
        </ul>
      )}
    </Collapsible>
  );
}
