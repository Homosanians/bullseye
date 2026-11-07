import { Bell, Eye, EyeOff, Lock, Pencil, Pin, PinOff, Users } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import type { SavedFilter } from '../api/types';
import type { FilterSummary } from '../api/types';
import { Badge } from '../components/Badge';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { SortableList } from '../components/SortableList';
import { type FeedChoice } from '../feed/feedChoice';
import { choiceOf } from '../feed/FeedPicker';
import { conditionWords } from './conditionWords';
import { placesInOrder, placesWith, type Filters } from './useFilters';
import { badgesOf, useFilterSummary } from './useFilterSummary';
import styles from './filters.module.css';

/** "46", "999+": a row's count in the last 24 h, on its own at the right. */
const countWords = (summary: FilterSummary | undefined) =>
  summary === undefined
    ? ''
    : `${summary.count.toLocaleString('en-US')}${summary.capped ? '+' : ''}`;

export interface FilterColumnProps {
  filters: Filters;
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The editor, shown under the selected filter. */
  editor: ReactNode;
  /** The cameras' names, for others' filters read here. */
  cameraName: (id: string) => string;
  /**
   * A wide screen edits in the middle column (E2 review): the fold here opens it there, the row
   * marked "Editing". Absent: the editor sits under the row.
   */
  editingElsewhere?: { id: string | null; onEdit: (id: string | null) => void };
}

/**
 * The Events page's left column (the events page plan, E-R3): All events and
 * Detections, then my filters, public and private, in my order: each dragged by its grip
 * (`SortableList`), with its pin and hide as small icon buttons on the row (no
 * "⋯" on rows); the filters I hid apart, to be shown again; for an administrator, others' private
 * filters, listed apart and read-only. A press on a row opens it, its editor under it.
 */
export function FilterColumn({
  filters,
  choice,
  onChoose,
  editor,
  cameraName,
  editingElsewhere,
}: FilterColumnProps) {
  const { lists } = filters;
  const [hiddenOpen, setHiddenOpen] = useState(false);
  const [othersOpen, setOthersOpen] = useState<string | null>(null);
  // The editor under the selected filter: open on my own filters and the public ones, folded on
  // All events and Detections, so the list under them stays in view; each filter keeps its choice.
  const [editing, setEditing] = useState<Readonly<Record<string, boolean>>>({});
  const [refusal, setRefusal] = useState<string | null>(null);
  const summary = useFilterSummary(filters);
  const pinnedIds = new Set(filters.places.filter((one) => one.pinned).map((one) => one.filterId));

  const place = (filterId: string, change: Parameters<typeof placesWith>[2]) => {
    setRefusal(null);
    filters.place(placesWith(filters, filterId, change)).catch(() => {
      setRefusal('Your order could not be saved.');
    });
  };

  const item = (filter: SavedFilter, mine: boolean, hidden = false, Tag: 'li' | 'div' = 'li') => {
    const value = choiceOf(filter);
    const current = value === choice;
    const pinned = filters.places.find((one) => one.filterId === filter.id)?.pinned === true;
    return (
      <Tag key={filter.id} className={styles.filtersItem}>
        <div className={styles.filtersItemRow}>
          <button
            type="button"
            className={styles.filtersListButton}
            aria-current={current ? 'true' : undefined}
            onClick={() => {
              onChoose(value);
            }}
          >
            <span className={styles.filtersListName}>{filter.name}</span>
            <span className={styles.filtersRowMeta}>
              {pinned && (
                <span className={styles.filtersMark} title="Pinned">
                  <Icon icon={Pin} size="sm" />
                  <span className={styles.filtersHiddenWords}>, pinned</span>
                </span>
              )}
              {filter.visibility === 'public' && filter.builtIn === null && (
                <span className={styles.filtersMark} title="Everyone sees it">
                  <Icon icon={Users} size="sm" />
                  <span className={styles.filtersHiddenWords}>, public</span>
                </span>
              )}
              {filter.visibility === 'private' && (
                <span className={styles.filtersMark} title="Only you see it">
                  <Icon icon={Lock} size="sm" />
                  <span className={styles.filtersHiddenWords}>, private</span>
                </span>
              )}
              {badgesOf(summary.get(filter.id)).map((badge) => (
                <Badge key={badge} variant="subtle">
                  {badge}
                </Badge>
              ))}
              {summary.get(filter.id)?.notifiesMe === true && (
                <span className={styles.filtersMark} title="Notifies you">
                  <Icon icon={Bell} size="sm" className={styles.filtersBellOn} />
                  <span className={styles.filtersHiddenWords}>, notifies you</span>
                </span>
              )}
              {summary.get(filter.id) !== undefined && (
                <span className={styles.filtersCount} title="In the last 24 h">
                  {countWords(summary.get(filter.id))}
                  <span className={styles.filtersHiddenWords}> in the last 24 h</span>
                </span>
              )}
            </span>
          </button>
          <span className={styles.filtersRowActions}>
            {editingElsewhere !== undefined && (
              <button
                type="button"
                className={styles.filtersRowAction}
                data-editing={editingElsewhere.id === filter.id || undefined}
                aria-pressed={editingElsewhere.id === filter.id}
                aria-label={`Edit ${filter.name}`}
                title={editingElsewhere.id === filter.id ? 'Being edited' : 'Edit'}
                onClick={() => {
                  if (editingElsewhere.id === filter.id) {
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
            {mine && (
              <>
                {!hidden && (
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
                  <Icon icon={hidden ? Eye : EyeOff} size="sm" />
                </button>
              </>
            )}
          </span>
        </div>
        {current &&
          (editingElsewhere !== undefined ? null : (
            <EditorFold
              filter={filter}
              open={editing[filter.id]}
              onOpen={(open) => {
                setEditing((was) => ({ ...was, [filter.id]: open }));
              }}
            >
              {editor}
            </EditorFold>
          ))}
      </Tag>
    );
  };

  return (
    <nav aria-label="Filters" className={styles.filtersColumn}>
      {lists.shown.length > 0 && (
        <SortableList
          label="Filters"
          items={lists.shown}
          keyOf={(filter) => filter.id}
          nameOf={(filter) => filter.name}
          render={(filter) => item(filter, true, false, 'div')}
          // Pinned first: a filter that is not pinned never goes above a pinned one.
          canDrop={(_key, order) =>
            order.every(
              (id, at) => at === 0 || !(pinnedIds.has(id) && !pinnedIds.has(order[at - 1] ?? '')),
            )
          }
          refusal="Pinned filters stay first: pin it to put it there"
          onMove={(keys) => {
            setRefusal(null);
            filters.place(placesInOrder(filters, keys)).catch(() => {
              setRefusal('Your order could not be saved.');
            });
          }}
        />
      )}
      {lists.hidden.length > 0 && (
        <>
          <button
            type="button"
            className={styles.filtersGroupToggle}
            aria-expanded={hiddenOpen}
            onClick={() => {
              setHiddenOpen((was) => !was);
            }}
          >
            Hidden ({lists.hidden.length})
          </button>
          {hiddenOpen && (
            <ul className={styles.filtersList}>
              {lists.hidden.map((filter) => item(filter, true, true))}
            </ul>
          )}
        </>
      )}
      {lists.others.length > 0 && (
        <>
          <h3 className={styles.filtersGroupTitle}>Others&apos; private filters</h3>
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
                  <span className={styles.filtersListName}>{filter.name}</span>
                  <span className={styles.filtersMark} title="Private">
                    <Icon icon={Lock} size="sm" />
                  </span>
                </button>
                {othersOpen === filter.id && (
                  <ul className={styles.filtersKept} aria-label={`${filter.name}: conditions`}>
                    {(filter.conditions?.all ?? []).length === 0 ? (
                      <li>Every event</li>
                    ) : (
                      (filter.conditions?.all ?? []).map((condition, index) => (
                        <li key={index}>{conditionWords(condition, cameraName)}</li>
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
        {shown ? 'Hide the conditions' : 'Conditions, Save as filter, Notify me'}
      </Button>
      {shown && children}
    </div>
  );
}
