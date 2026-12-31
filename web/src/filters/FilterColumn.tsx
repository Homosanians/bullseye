import {
  ArrowUpDown,
  Bell,
  Eye,
  EyeOff,
  Lock,
  Pencil,
  Pin,
  PinOff,
  Plus,
  Users,
} from 'lucide-react';
import { Fragment, useState, type ReactNode } from 'react';
import type { SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { SortableList } from '../components/SortableList';
import { Count, countOf } from '../components/TitleCount';
import { type FeedChoice } from '../feed/feedChoice';
import { choiceOf } from '../feed/FeedPicker';
import { useModuleConditionWords } from '../modules/conditions';
import { conditionWords } from './conditionWords';
import { filterSections, OTHER_GROUP, SYSTEM_GROUP, type FilterSection } from './filterGroups';
import { placesInOrder, placesWith, type Filters } from './useFilters';
import { useFilterSummary } from './useFilterSummary';
import styles from './filters.module.css';

export interface FilterColumnProps {
  filters: Filters;
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The editor, shown under the selected filter. */
  editor: ReactNode;
  /** The cameras' names, for others' filters read here. */
  cameraName: (id: string) => string;
  /**
   * A wide screen edits in the middle column: the row's pencil opens it there.
   * Absent: the editor sits under the row.
   */
  editingElsewhere?: { id: string | null; onEdit: (id: string | null) => void };
  /** Edit list: grips, pin and hide on the rows, the hidden ones greyed. */
  arranging?: boolean;
  /** "+ New filter" at the end of the list: an editor for a draft, saved only on Save. */
  onNew?: () => void;
}

/**
 * The Events page's left column:
 * the filters in the one grouping every filter list shares (`filterSections`): System (All events,
 * Detections), Mine, Shared, and any group a module adds, a hairline between groups and each but
 * System under its name. Each
 * row is one line: a bell when it notifies me (or people when it notifies everyone), the name, and
 * its count, where the pencil shows on hover, focus and the selected row. Pin, hide and the grips
 * are only in Edit list, where the hidden filters show greyed; All events and Detections stay
 * first. For an administrator, others' private filters, apart and read-only.
 */
export function FilterColumn({
  filters,
  choice,
  onChoose,
  editor,
  cameraName,
  editingElsewhere,
  arranging = false,
  onNew,
}: FilterColumnProps) {
  const { lists } = filters;
  const [othersOpen, setOthersOpen] = useState<string | null>(null);
  // The editor under the selected filter (no middle column): open on my own filters and the
  // public ones, folded on All events and Detections until asked; each filter keeps its choice.
  const [editing, setEditing] = useState<Readonly<Record<string, boolean>>>({});
  const [refusal, setRefusal] = useState<string | null>(null);
  const summary = useFilterSummary(filters);
  const moduleWords = useModuleConditionWords();
  const pinnedIds = new Set(filters.places.filter((one) => one.pinned).map((one) => one.filterId));
  const hiddenIds = new Set(lists.hidden.map((filter) => filter.id));
  // Edit list shows the hidden ones too, greyed, each in its group.
  const sections = filterSections(arranging ? lists.ordered : lists.shown, lists.groups);
  const shownIn = (section: FilterSection) =>
    section.filters.filter((filter) => !hiddenIds.has(filter.id));
  const otherLabel =
    lists.groups.find((group) => group.id === OTHER_GROUP)?.label ?? "Other people's";

  const failed = () => {
    setRefusal('Your order could not be saved.');
  };
  const place = (filterId: string, change: Parameters<typeof placesWith>[2]) => {
    setRefusal(null);
    filters.place(placesWith(filters, filterId, change)).catch(failed);
  };

  /** Pin (my own filters only) and hide or show, in Edit list. */
  const arrangeActions = (filter: SavedFilter, hidden: boolean) => {
    const pinned = pinnedIds.has(filter.id);
    return (
      <span className={styles.filtersArrangeActions}>
        {!hidden && filter.builtIn === null && (
          <button
            type="button"
            className={styles.filtersRowAction}
            aria-label={pinned ? `Unpin ${filter.name}` : `Pin ${filter.name} to the top`}
            title={pinned ? 'Unpin' : 'Pin to the top'}
            onClick={() => {
              place(filter.id, { pinned: !pinned });
            }}
          >
            <Icon icon={pinned ? PinOff : Pin} size="sm" />
          </button>
        )}
        <button
          type="button"
          className={styles.filtersRowAction}
          aria-label={
            hidden ? `Show ${filter.name} in my lists` : `Hide ${filter.name} from my lists`
          }
          title={hidden ? 'Show in my lists' : 'Hide from my lists'}
          onClick={() => {
            place(filter.id, { hidden: !hidden });
          }}
        >
          <Icon icon={hidden ? EyeOff : Eye} size="sm" />
        </button>
      </span>
    );
  };

  const item = (filter: SavedFilter, hidden = false, Tag: 'li' | 'div' = 'li') => {
    const value = choiceOf(filter);
    const current = value === choice;
    const told = summary.get(filter.id);
    const beingEdited = editingElsewhere?.id === filter.id;
    return (
      <Tag key={filter.id} className={styles.filtersItem}>
        <div className={styles.filtersItemRow} data-hidden={hidden || undefined}>
          <button
            type="button"
            className={styles.filtersListButton}
            aria-current={current ? 'true' : undefined}
            disabled={hidden}
            title={filter.name}
            onClick={() => {
              onChoose(value);
            }}
          >
            <span className={styles.filtersRowIcon}>
              {told?.notifiesMe === true ? (
                <span className={styles.filtersMark} title="Notifies you">
                  <Icon icon={Bell} size="sm" className={styles.filtersBellOn} />
                </span>
              ) : told?.notifiesEveryone === true ? (
                <span className={styles.filtersMark} title="Notifies everyone">
                  <Icon icon={Users} size="sm" />
                </span>
              ) : null}
            </span>
            <span className={styles.filtersListName}>{filter.name}</span>
            {told?.notifiesMe === true ? (
              <span className={styles.filtersHiddenWords}>, notifies you</span>
            ) : told?.notifiesEveryone === true ? (
              <span className={styles.filtersHiddenWords}>, notifies everyone</span>
            ) : null}
            {hidden && (
              <span className={styles.filtersMark} title="Hidden">
                <Icon icon={EyeOff} size="sm" />
                <span className={styles.filtersHiddenWords}>, hidden</span>
              </span>
            )}
            {!arranging && told !== undefined && told.count !== null && (
              <>
                {/* "46", "999+": the row's count in the last 24 h, at its right (`Count`). */}
                <Count
                  count={countOf(told.count, told.capped)}
                  className={styles.filtersCount}
                  title="In the last 24 h"
                />
                <span className={styles.filtersHiddenWords}> in the last 24 h</span>
              </>
            )}
          </button>
          {arranging
            ? arrangeActions(filter, hidden)
            : editingElsewhere !== undefined && (
                // In the count's place: shown on hover, focus and the selected row.
                <button
                  type="button"
                  className={styles.filtersEditButton}
                  data-editing={beingEdited || undefined}
                  data-current={current || undefined}
                  aria-pressed={beingEdited}
                  aria-label={`Edit ${filter.name}`}
                  title={beingEdited ? 'Being edited' : 'Edit'}
                  onClick={() => {
                    if (beingEdited) {
                      editingElsewhere.onEdit(null);
                      return;
                    }
                    if (!current) onChoose(value);
                    editingElsewhere.onEdit(filter.id);
                  }}
                >
                  <Icon icon={Pencil} size="sm" />
                </button>
              )}
        </div>
        {current && !arranging && editingElsewhere === undefined && (
          <EditorFold
            filter={filter}
            open={editing[filter.id]}
            onOpen={(open) => {
              setEditing((was) => ({ ...was, [filter.id]: open }));
            }}
          >
            {editor}
          </EditorFold>
        )}
      </Tag>
    );
  };

  /** One group: a sortable list in Edit list (System keeps its order), its hidden ones under it. */
  const group = (section: FilterSection) => {
    const shown = shownIn(section);
    const hidden = section.filters.filter((filter) => hiddenIds.has(filter.id));
    if (!arranging || section.id === SYSTEM_GROUP) {
      return (
        <ul className={styles.filtersList} aria-label={section.label ?? undefined}>
          {section.filters.map((filter) => item(filter, hiddenIds.has(filter.id)))}
        </ul>
      );
    }
    return (
      <>
        {shown.length > 0 && (
          <SortableList
            label={section.label ?? 'Filters'}
            items={shown}
            keyOf={(filter) => filter.id}
            nameOf={(filter) => filter.name}
            render={(filter) => item(filter, false, 'div')}
            // Pinned first: a filter that is not pinned never goes above a pinned one.
            canDrop={(_key, order) =>
              order.every(
                (id, at) => at === 0 || !(pinnedIds.has(id) && !pinnedIds.has(order[at - 1] ?? '')),
              )
            }
            refusal="Pinned filters stay first: pin it to put it there"
            onMove={(keys) => {
              setRefusal(null);
              // The other groups keep their order; System stays first, as it is.
              const order = sections.flatMap((one) =>
                one.id === section.id ? keys : shownIn(one).map((filter) => filter.id),
              );
              filters.place(placesInOrder(filters, order)).catch(failed);
            }}
          />
        )}
        {hidden.length > 0 && (
          <ul className={styles.filtersList} aria-label="Hidden filters">
            {hidden.map((filter) => item(filter, true))}
          </ul>
        )}
      </>
    );
  };

  return (
    <nav
      aria-label="Filters"
      className={styles.filtersColumn}
      data-arranging={arranging || undefined}
    >
      {sections.map((section, at) => (
        <Fragment key={section.id}>
          {at > 0 && <hr className={styles.filtersSeparator} />}
          {/* Whose they are: System's two rows say it themselves. */}
          {section.label !== null && <h3 className={styles.filtersGroupTitle}>{section.label}</h3>}
          {group(section)}
        </Fragment>
      ))}
      {onNew !== undefined && !arranging && (
        <Button variant="link" className={styles.filtersNew} onClick={onNew}>
          <Icon icon={Plus} size="sm" />
          New filter
        </Button>
      )}
      {lists.others.length > 0 && (
        <>
          <hr className={styles.filtersSeparator} />
          <h3 className={styles.filtersGroupTitle}>{otherLabel}</h3>
          <p className={styles.filtersNote}>Read only: their results are their owners&apos;.</p>
          <ul className={styles.filtersList}>
            {lists.others.map((filter) => (
              <li key={filter.id} className={styles.filtersItem}>
                <button
                  type="button"
                  className={styles.filtersListButton}
                  aria-expanded={othersOpen === filter.id}
                  onClick={() => {
                    setOthersOpen((was) => (was === filter.id ? null : filter.id));
                  }}
                >
                  <span className={styles.filtersRowIcon}>
                    <span className={styles.filtersMark} title="Private">
                      <Icon icon={Lock} size="sm" />
                    </span>
                  </span>
                  <span className={styles.filtersListName}>{filter.name}</span>
                </button>
                {othersOpen === filter.id && (
                  <ul className={styles.filtersKept} aria-label={`${filter.name}: conditions`}>
                    {(filter.conditions?.all ?? []).length === 0 ? (
                      <li>Every event</li>
                    ) : (
                      (filter.conditions?.all ?? []).map((condition, index) => (
                        <li key={index}>
                          {conditionWords(condition, cameraName, undefined, moduleWords)}
                        </li>
                      ))
                    )}
                  </ul>
                )}
              </li>
            ))}
          </ul>
        </>
      )}
      {refusal !== null && (
        <p role="alert" className={styles.filtersError}>
          {refusal}
        </p>
      )}
    </nav>
  );
}

/** The list header's "Edit list" (a sort icon beside the fold toggle), and Done while it is on. */
export function EditListToggle({
  arranging,
  onArrange,
}: {
  arranging: boolean;
  onArrange: (arranging: boolean) => void;
}) {
  return arranging ? (
    <Button
      variant="secondary"
      onClick={() => {
        onArrange(false);
      }}
    >
      Done
    </Button>
  ) : (
    <button
      type="button"
      className={styles.filtersRowAction}
      aria-label="Edit list"
      title="Edit list: order, pin and hide"
      onClick={() => {
        onArrange(true);
      }}
    >
      <Icon icon={ArrowUpDown} size="sm" />
    </button>
  );
}

/**
 * The editor under the selected filter, folded or open: open on my own filters and the public
 * ones, folded on All events and Detections (so the list under them stays in view) until asked.
 */
export function EditorFold({
  filter,
  open,
  onOpen,
  children,
}: {
  filter: Pick<SavedFilter, 'builtIn'>;
  /** The choice made, or undefined for the default. */
  open?: boolean;
  onOpen: (open: boolean) => void;
  children: ReactNode;
}) {
  const shown = open ?? filter.builtIn === null;
  return (
    <div className={styles.filtersFold}>
      <Button
        variant="link"
        className={styles.filtersEditToggle}
        aria-expanded={shown}
        onClick={() => {
          onOpen(!shown);
        }}
      >
        {shown ? 'Hide the conditions' : 'Conditions, Save as copy, Notify me'}
      </Button>
      {shown && children}
    </div>
  );
}
