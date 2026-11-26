import { ListFilter } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type { ListMenuOption } from '../components/ListMenu';
import { MenuButton } from '../components/MenuButton';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select, type SelectOption } from '../components/Select';
import { filterIncludesCamera } from '../filters/cameraScope';
import { filterSections, sectionedItems } from '../filters/filterGroups';
import { isSystemFilter, type FilterLists } from '../filters/useFilters';
import { DEFAULT_CHOICE, type FeedChoice, filterChoice, filterIdOf } from './feedChoice';
import styles from './feed.module.css';

export interface FeedPickerProps {
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  /** The saved filters (`useFilters().lists`): the same list and order as the Events page's left column. */
  lists: FilterLists;
  /**
   * On a phone: All | Detections in a segmented control and the saved filters behind one menu
   * button, on one line that never scrolls sideways.
   */
  chips: boolean;
  /** A one-camera feed's camera: only the filters whose cameras include it are listed. */
  cameraId?: string | null;
  /**
   * A phone's Events page: its conditions sheet opens from the menu's last row ("Edit conditions",
   * with how many are set), so the line holds one filter control.
   */
  conditions?: { count: number; onOpen: () => void };
}

/** The menu's row that opens the conditions: a command among the values. */
const CONDITIONS = 'conditions';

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

/** The menu's row that clears a saved filter: the feed goes back to its default list. */
const NONE = 'none';

/**
 * The phone's picker (the outlined pill row looked old-fashioned): All |
 * Detections in a segmented control filling the line, then the saved filters behind one menu
 * button that names the chosen one in the accent, or reads Filters. The choice is one value: a
 * filter chosen checks no segment, a segment tapped replaces the filter, and None goes back to
 * Detections. The menu keeps the one grouping, a hairline before each group.
 */
function PhonePicker({
  choice,
  onChoose,
  options,
  conditions,
}: {
  choice: FeedChoice;
  onChoose: (choice: FeedChoice) => void;
  options: readonly PickerOption[];
  conditions: FeedPickerProps['conditions'];
}) {
  const { t } = useTranslation('core');
  const saved = options.filter((option) => filterIdOf(option.value) !== null);
  const chosen = saved.find((option) => option.value === choice) ?? null;
  const values: ListMenuOption[] =
    saved.length === 0
      ? [{ value: NONE, label: t('feedPicker.noSavedFilters'), disabled: true }]
      : [
          { value: NONE, label: t('feedPicker.none') },
          ...saved.map((option, at) => ({
            value: option.value,
            label: option.label,
            divider: at === 0 || saved[at - 1]?.group !== option.group,
          })),
        ];
  const items: ListMenuOption[] =
    conditions === undefined
      ? values
      : [
          ...values,
          {
            value: CONDITIONS,
            label: t('feedPicker.editConditions', { count: conditions.count }),
            command: true,
            divider: true,
          },
        ];
  return (
    <div className={styles.feedPicker}>
      {/* A filter chosen checks neither segment: '' is no option's value. */}
      <SegmentedControl<'all' | 'detections' | ''>
        label={t('feedPicker.show')}
        fill
        className={styles.feedPickerSegments}
        options={[
          { value: 'all', label: t('feedPicker.all') },
          { value: 'detections', label: t('feedPicker.detections') },
        ]}
        value={choice === 'all' || choice === 'detections' ? choice : ''}
        onChange={(segment) => {
          if (segment !== '') onChoose(segment);
        }}
      />
      <MenuButton
        label={
          chosen === null
            ? t('feedPicker.savedFilters')
            : t('feedPicker.savedFilter', { name: chosen.label })
        }
        menuLabel={t('feedPicker.savedFilters')}
        icon={ListFilter}
        words={chosen === null ? t('feedPicker.filters') : chosen.label}
        chosen={chosen !== null}
        value={chosen === null ? (saved.length === 0 ? '' : NONE) : chosen.value}
        options={items}
        onChoose={(value) => {
          if (value === CONDITIONS) conditions?.onOpen();
          else onChoose(value === NONE ? DEFAULT_CHOICE : (value as FeedChoice));
        }}
      />
    </div>
  );
}

/**
 * What the feed shows: the saved filters in the one grouping every filter list
 * shares (`filterSections`). A select in a panel, a hairline and a small label between groups;
 * on a phone All | Detections and a menu of the saved filters (`PhonePicker`).
 */
export function FeedPicker({
  choice,
  onChoose,
  lists,
  chips,
  cameraId = null,
  conditions,
}: FeedPickerProps) {
  const options = pickerOptions(lists, choice, cameraId);
  if (chips) {
    return (
      <PhonePicker choice={choice} onChoose={onChoose} options={options} conditions={conditions} />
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
