import { Lock, Pin, Users } from 'lucide-react';
import { useState, type ReactNode } from 'react';
import type { SavedFilter } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import { MenuButton } from '../components/MenuButton';
import { type FeedChoice } from '../feed/feedChoice';
import { choiceOf } from '../feed/FeedPicker';
import { conditionWords } from './conditionWords';
import { placesWith, type Filters } from './useFilters';
import styles from './filters.module.css';

export interface FilterColumnProps {
  filters: Filters;
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The editor, shown under the selected filter. */
  editor: ReactNode;
  /** The cameras' names, for others' filters read here. */
  cameraName: (id: string) => string;
}

/**
 * The Events page's left column (the events page plan, E-R3): All events and
 * Detections, then my filters, public and private, in my order, each with its "⋯" (pin, move,
 * hide); the filters I hid apart, to be shown again; for an administrator, others' private
 * filters, listed apart and read-only. The selected filter's editor sits under it.
 */
export function FilterColumn({ filters, choice, onChoose, editor, cameraName }: FilterColumnProps) {
  const { lists } = filters;
  const [hiddenOpen, setHiddenOpen] = useState(false);
  const [othersOpen, setOthersOpen] = useState<string | null>(null);
  // The editor under the selected filter: open on my own filters and the public ones, folded on
  // All events and Detections, so the list under them stays in view; each filter keeps its choice.
  const [editing, setEditing] = useState<Readonly<Record<string, boolean>>>({});
  const [refusal, setRefusal] = useState<string | null>(null);

  const place = (filterId: string, change: Parameters<typeof placesWith>[2]) => {
    setRefusal(null);
    filters.place(placesWith(filters, filterId, change)).catch(() => {
      setRefusal('Your order could not be saved.');
    });
  };

  const item = (filter: SavedFilter, mine: boolean, hidden = false) => {
    const value = choiceOf(filter);
    const current = value === choice;
    const pinned = filters.places.find((one) => one.filterId === filter.id)?.pinned === true;
    const shownAt = lists.shown.indexOf(filter);
    return (
      <li key={filter.id} className={styles.filtersItem}>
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
          </button>
          {mine && (
            <MenuButton
              rowAction
              label={`${filter.name}: place`}
              menuLabel={filter.name}
              options={
                hidden
                  ? [{ value: 'show', label: 'Show in my lists' }]
                  : [
                      { value: 'pin', label: pinned ? 'Unpin' : 'Pin to the top' },
                      { value: 'up', label: 'Move up', disabled: shownAt <= 0 },
                      {
                        value: 'down',
                        label: 'Move down',
                        disabled: shownAt < 0 || shownAt >= lists.shown.length - 1,
                      },
                      { value: 'hide', label: 'Hide from my lists' },
                    ]
              }
              onChoose={(command) => {
                if (command === 'pin') place(filter.id, { pinned: !pinned });
                else if (command === 'up') place(filter.id, { move: -1 });
                else if (command === 'down') place(filter.id, { move: 1 });
                else if (command === 'hide') place(filter.id, { hidden: true });
                else place(filter.id, { hidden: false });
              }}
            />
          )}
        </div>
        {current && (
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
      </li>
    );
  };

  return (
    <nav aria-label="Filters" className={styles.filtersColumn}>
      <ul className={styles.filtersList}>{lists.builtIns.map((filter) => item(filter, false))}</ul>
      {lists.shown.length > 0 && (
        <>
          <h3 className={styles.filtersGroupTitle}>My filters</h3>
          <ul className={styles.filtersList}>{lists.shown.map((filter) => item(filter, true))}</ul>
        </>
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
    <>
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
    </>
  );
}
