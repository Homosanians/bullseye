import { PanelLeftClose, PanelLeftOpen } from 'lucide-react';
import { useId, useState, type ReactNode } from 'react';
import {
  ALL_CAMERAS,
  cameraFilterOf,
  cameraItemId,
  camerasMatching,
  camerasShown,
  camerasTicked,
  cameraTreeChange,
  cameraTreeChecked,
  type CameraFilter,
} from './cameraTree';
import { Checkbox } from './Checkbox';
import { CheckboxTree, type CheckboxTreeItem } from './CheckboxTree';
import { Collapsible } from './Collapsible';
import { cx } from './cx';
import { Group } from './Grouping';
import { Icon } from './Icon';
import { SearchField } from './SearchField';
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
  /** Beside the fold toggle while open: the head's own actions (the Events list's "Edit list"). */
  headActions?: ReactNode;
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
  headActions,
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
          {open && headActions}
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
  /** Under the options, in their group: what acts on them all ("Select all actions"). */
  after?: ReactNode;
}

/**
 * One group of a filter column: a collapsible heading over checkboxes named "Online (8)". What is
 * in it (a search, the options, a link that acts on them) is one group, `--space-row` apart.
 */
export function FilterGroup({
  title,
  options,
  onToggle,
  empty,
  defaultOpen = true,
  top,
  after,
}: FilterGroupProps) {
  return (
    <Collapsible title={title} defaultOpen={defaultOpen} className={styles.group}>
      <Group>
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
        {after}
      </Group>
    </Collapsible>
  );
}

export interface CameraFilterCamera {
  id: string;
  name: string;
  /** How many items the camera has; shown after its name, and the total after "All cameras". */
  count?: number;
}

export interface CameraFilterGroupProps {
  /** The cameras of the list, in the order shown. */
  cameras: readonly CameraFilterCamera[];
  /** The chosen camera ids; none (with `none` false) is no camera filter, every camera ticked. */
  chosen: readonly string[];
  /** Every camera was cleared: no box is ticked and no camera is shown. */
  none?: boolean;
  onChange: (filter: CameraFilter) => void;
  /**
   * Inside a panel's group (View options): the search and the tree only, with no "Cameras"
   * heading and no divider of its own; the group around it names it.
   */
  plain?: boolean;
}

/**
 * The cameras of a filter column, as the event types are: a camera search over a tree with one
 * parent, "All cameras", that ticks or clears the cameras under it and shows whether all or some
 * are ticked. Ticked is shown: with no camera filter every box is ticked, and
 * with every box cleared no camera is shown. While the list is searched it shows the matching
 * cameras and the chosen ones (so each can be cleared), and the parent says "All matching
 * cameras" and acts on the matching ones only.
 */
export function CameraFilterGroup({
  cameras,
  chosen,
  none = false,
  onChange,
  plain = false,
}: CameraFilterGroupProps) {
  const [search, setSearch] = useState('');
  const all = cameras.map((camera) => camera.id);
  const ticked = camerasTicked(all, { chosen, none });
  const matching = camerasMatching(cameras, search);
  const shown = camerasShown(cameras, search, chosen);
  const ids = shown.map((camera) => camera.id);
  const matchingIds = matching.map((camera) => camera.id);
  const checked = cameraTreeChecked(ids, ticked);
  const counted = matching.length > 0 && matching.every((camera) => camera.count !== undefined);
  const total = matching.reduce((sum, camera) => sum + (camera.count ?? 0), 0);
  const words = search.trim() === '' ? 'All cameras' : 'All matching cameras';
  const label = (name: string, count: number | undefined) =>
    count === undefined ? (
      <Truncate>{name}</Truncate>
    ) : (
      <span className={styles.optionLabel}>
        <Truncate>{name}</Truncate> <span className={styles.count}>({count})</span>
      </span>
    );
  const items: CheckboxTreeItem[] = [
    {
      id: ALL_CAMERAS,
      label: label(words, counted ? total : undefined),
      title: words,
      fold: 'open',
      children: shown.map((camera) => ({
        id: cameraItemId(camera.id),
        label: label(camera.name, camera.count),
        title: camera.name,
      })),
    },
  ];
  // The camera search and its tree are one group.
  const body = (
    <Group>
      <div className={styles.groupTop}>
        <SearchField
          label="Search cameras"
          placeholder="Search cameras"
          value={search}
          onChange={(event) => {
            setSearch(event.target.value);
          }}
        />
      </div>
      {shown.length === 0 ? (
        <p className={styles.empty}>No cameras</p>
      ) : (
        <CheckboxTree
          label="Cameras"
          items={items}
          checked={checked}
          tickParents
          mixedTicksAll
          onChange={(next) => {
            onChange(
              cameraFilterOf(all, cameraTreeChange(ids, matchingIds, ticked, checked, next)),
            );
          }}
        />
      )}
    </Group>
  );
  if (plain) return body;
  return (
    <Collapsible title="Cameras" defaultOpen className={styles.group}>
      {body}
    </Collapsible>
  );
}
