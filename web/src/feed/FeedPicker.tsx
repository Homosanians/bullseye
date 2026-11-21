import { Fragment } from 'react';
import { Select, type SelectOption } from '../components/Select';
import { ToggleChip } from '../components/ToggleChip';
import { filterIncludesCamera } from '../filters/cameraScope';
import { filterSections, sectionedItems } from '../filters/filterGroups';
import { isSystemFilter, type FilterLists } from '../filters/useFilters';
import { type FeedChoice, filterChoice } from './feedChoice';
import styles from './feed.module.css';

export interface FeedPickerProps {
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The saved filters (`useFilters().lists`): the same list and order as the Events page's left column. */
  lists: FilterLists;
  /** On a phone the choices are chips in a row that scrolls sideways. */
  chips: boolean;
  /** A one-camera feed's camera: only the filters whose cameras include it are listed. */
  cameraId?: string | null;
}

/** The choice of a listed filter: a built-in is its own list, any other is `filter:<id>`. */
export function choiceOf(filter: { id: string; builtIn: string | null }): FeedChoice {
  if (filter.builtIn === 'all_events') return 'all';
  if (filter.builtIn === 'detections') return 'detections';
  return filterChoice(filter.id);
}

export interface PickerOption extends SelectOption {
  value: FeedChoice;
  group: string;
  groupLabel: string | null;
}

/**
 * The pickers' options, in the one grouping (2026-11-08): System (All events, Detections), then
 * Mine and Shared in my order, pinned first. A hidden one is listed while chosen, in its own
 * place, never moved to the end. Others' private filters are not offered: the feed reads only
 * filters I may use. A one-camera feed (`cameraId`) lists only the filters whose cameras include
 * it, one with no events yet too; All events and Detections always.
 */
export function pickerOptions(
  lists: FilterLists,
  choice: FeedChoice,
  cameraId: string | null = null,
): PickerOption[] {
  const listed = lists.ordered.filter(
    (filter) =>
      !isSystemFilter(filter) &&
      (!lists.hidden.includes(filter) || choiceOf(filter) === choice) &&
      (cameraId === null || filter.builtIn !== null || filterIncludesCamera(filter, cameraId)),
  );
  return sectionedItems(filterSections(listed, lists.groups)).map(
    ({ filter, group, groupLabel }) => ({
      value: choiceOf(filter),
      label: filter.name,
      group,
      groupLabel,
    }),
  );
}

/**
 * What the feed shows: the saved filters in the one grouping every filter list
 * shares (`filterSections`). A select in a panel, a hairline and a small label between groups;
 * chips on a phone, where a tap is one step, a hairline between groups.
 */
export function FeedPicker({ choice, onChoose, lists, chips, cameraId = null }: FeedPickerProps) {
  const options = pickerOptions(lists, choice, cameraId);
  if (chips) {
    return (
      <div className={styles.feedChips} role="group" aria-label="Show">
        {options.map((option, at) => (
          <Fragment key={option.value}>
            {/* A hairline between groups; chips carry no group label. */}
            {at > 0 && options[at - 1]?.group !== option.group && (
              <span className={styles.feedChipsDivider} aria-hidden="true" />
            )}
            <ToggleChip
              pressed={option.value === choice}
              onPress={() => {
                onChoose(option.value);
              }}
            >
              {option.label}
            </ToggleChip>
          </Fragment>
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
