import { ListFilter } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import type { ListMenuOption } from '../components/ListMenu';
import { MenuButton } from '../components/MenuButton';
import { SegmentedControl } from '../components/SegmentedControl';
import type { SelectOption } from '../components/Select';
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
  /** A one-camera feed's camera: only the filters whose cameras include it are listed. */
  cameraId?: string | null;
  /**
   * The Events page below a wide screen: its conditions sheet opens from the menu's last row ("Edit
   * conditions", with how many are set), so the line holds one filter control.
   */
  conditions?: { count: number; onOpen: () => void };
  /** The Events page below a wide screen: "New filter" stands with the menu's own commands. */
  onNew?: () => void;
}

/** The menu's rows that are commands among the values: a new filter, and the conditions. */
const NEW = 'new';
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
 * What the feed shows (option A, on a phone and in a panel alike,
 * the outlined pill row and the drop-down retired): All | Detections in a segmented control
 * filling the line, then the saved filters behind one menu button that names the chosen one in
 * the accent, or reads Filters. The choice is one value: a filter chosen checks no segment, a
 * segment tapped replaces the filter, and None goes back to Detections from a filter (picked again
 * over All or Detections, it changes nothing). A remembered filter this feed does not list (a
 * one-camera feed it leaves out) shows Detections, as the feed does. The menu keeps the one
 * grouping (`filterSections`), a hairline and the group's name before each group; the Events page's
 * commands, New filter and its conditions, are its last rows, apart.
 */
export function FeedPicker({
  choice,
  onChoose,
  lists,
  cameraId = null,
  conditions,
  onNew,
}: FeedPickerProps) {
  const { t } = useTranslation('core');
  const options = pickerOptions(lists, choice, cameraId);
  const saved = options.filter((option) => filterIdOf(option.value) !== null);
  const chosen = saved.find((option) => option.value === choice) ?? null;
  // A segment's choice; a saved filter not listed here shows Detections, the list the feed reads.
  const segment: 'all' | 'detections' | '' =
    choice === 'all' || choice === 'detections' ? choice : chosen === null ? 'detections' : '';
  const values: ListMenuOption[] =
    saved.length === 0
      ? [{ value: NONE, label: t('feedPicker.noSavedFilters'), disabled: true }]
      : [
          { value: NONE, label: t('feedPicker.none') },
          ...saved.map((option, at) => ({
            value: option.value,
            label: option.label,
            divider: at === 0 || saved[at - 1]?.group !== option.group,
            groupLabel: option.groupLabel ?? null,
          })),
        ];
  const commands: ListMenuOption[] = [
    ...(onNew === undefined ? [] : [{ value: NEW, label: t('filters.newFilter') }]),
    ...(conditions === undefined
      ? []
      : [
          {
            value: CONDITIONS,
            label: t('feedPicker.editConditions', { count: conditions.count }),
          },
        ]),
  ].map((option, at) => ({ ...option, command: true, divider: at === 0 }));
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
        value={segment}
        onChange={(next) => {
          if (next !== '') onChoose(next);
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
        options={[...values, ...commands]}
        // A menu with commands opens within the thumb's reach on a phone.
        sheet={commands.length > 0}
        onChoose={(value) => {
          if (value === CONDITIONS) conditions?.onOpen();
          else if (value === NEW) onNew?.();
          else if (value !== NONE) onChoose(value as FeedChoice);
          // None leaves All or Detections as they are; only a chosen filter goes back to the default.
          else if (filterIdOf(choice) !== null) onChoose(DEFAULT_CHOICE);
        }}
      />
    </div>
  );
}
