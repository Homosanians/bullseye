import { Select } from '../components/Select';
import { ToggleChip } from '../components/ToggleChip';
import type { FilterLists } from '../filters/useFilters';
import { type FeedChoice, filterChoice, filterIdOf } from './feedChoice';
import styles from './feed.module.css';

export interface FeedPickerProps {
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The saved filters (`useFilters().lists`): the same list and order as the Events page's left column. */
  lists: FilterLists;
  /** On a phone the choices are chips in a row that scrolls sideways. */
  chips: boolean;
}

/** The choice of a listed filter: a built-in is its own list, any other is `filter:<id>`. */
export function choiceOf(filter: { id: string; builtIn: string | null }): FeedChoice {
  if (filter.builtIn === 'all_events') return 'all';
  if (filter.builtIn === 'detections') return 'detections';
  return filterChoice(filter.id);
}

/** The pickers' options: All events, Detections, then my filters shown (one hidden is listed while chosen). */
export function pickerOptions(
  lists: FilterLists,
  choice: FeedChoice,
): { value: FeedChoice; label: string }[] {
  const chosenId = filterIdOf(choice);
  return [
    ...lists.builtIns,
    ...lists.shown,
    ...lists.hidden.filter((filter) => filter.id === chosenId),
  ].map((filter) => ({ value: choiceOf(filter), label: filter.name }));
}

/**
 * What the feed shows: All events, Detections, then my placed filters, public and
 * private, in my order: the list the Events page shows on the left. A select in a panel; chips
 * on a phone, where a tap is one step.
 */
export function FeedPicker({ choice, onChoose, lists, chips }: FeedPickerProps) {
  const options = pickerOptions(lists, choice);
  if (chips) {
    return (
      <div className={styles.feedChips} role="group" aria-label="Show">
        {options.map((option) => (
          <ToggleChip
            key={option.value}
            pressed={option.value === choice}
            onPress={() => {
              onChoose(option.value);
            }}
          >
            {option.label}
          </ToggleChip>
        ))}
      </div>
    );
  }
  return (
    <Select
      label="Show"
      hideLabel
      className={styles.feedSelect}
      options={options}
      value={options.some((option) => option.value === choice) ? choice : 'detections'}
      onChange={(event) => {
        onChoose(event.target.value as FeedChoice);
      }}
    />
  );
}
