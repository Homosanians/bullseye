import { LayoutGrid, List, ListFilter } from 'lucide-react';
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import {
  PROFILE_M_KINDS,
  PROFILE_T_KINDS,
  type Device,
  type EventClass,
  type EventHit,
  type EventKind,
  type FeedFilter,
  type FeedShow,
  type SavedFilter,
} from '../../api/types';
import { BottomSheet } from '../../components/BottomSheet';
import { Modal } from '../../components/Modal';
import { Button } from '../../components/Button';
import { Chip } from '../../components/Chip';
import { Icon } from '../../components/Icon';
import { SegmentedControl } from '../../components/SegmentedControl';
import { Select } from '../../components/Select';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { DESKTOP_QUERY, TABLET_QUERY } from '../../breakpoints';
import { classesOf, isCameraStatus } from '../../events/eventWords';
import { useEventKinds } from '../../events/useKindClasses';
import { filterChoice, filterIdOf, showOf, type FeedChoice } from '../../feed/feedChoice';
import { FeedPicker, choiceOf } from '../../feed/FeedPicker';
import { useFeedState, type FeedState } from '../../feed/useFeedState';
import { EditListToggle, EditorFold, FilterColumn } from '../../filters/FilterColumn';
import { FilterEditor, newFilterDraft } from '../../filters/FilterEditor';
import { ResultFilterActions } from '../../filters/ResultFilterActions';
import { replaceAddress } from '../../navigation';
import { formatClock, formatDateWords } from '../../time/boxTime';
import { useNow } from '../useNow';
import { useZoneClock } from '../useZoneClock';
import type { ZoneClock } from '../zoneClock';
import { neighboursOf } from '../search/clipWindow';
import { CustomRange } from '../search/CustomRange';
import { EventResults, daysOf, type ResultsView } from '../search/EventResults';
import { QuickPlayer } from '../search/QuickPlayer';
import { SearchFilters } from '../search/SearchFilters';
import { searchesNothing, type EventSearchState, type RangePreset } from '../search/searchAddress';
import {
  kindGroupWords,
  kindTag,
  kindWords,
  wholeSourceWords,
  withoutDiagnostics,
} from '../search/searchWords';
import { searchZone } from '../search/searchZone';
import type { EventSearch } from '../search/useEventSearch';
import { EventDetails } from './EventDetails';
import { LIST_AS_IS, eventsHref, isListAsIs, parseEvents } from './eventsAddress';
import { useFeedResults, useLiveSearch } from './useEventsResults';
import { useSelection } from './useSelection';
import styles from './events.module.css';

/** The page's three layouts (E-R2), from the design system's widths (`breakpoints.ts`). */
export type EventsLayout = 'wide' | 'mid' | 'narrow';

/**
 * Wide (1024 px and up): the lists and conditions, the results and the player, in three columns.
 * Mid (600 to 1023 px): the results and the player; the lists and conditions in a sheet behind
 * Filters. Narrow (a phone, and a screen that cannot say its width): the results; the conditions
 * in a sheet and the player in a sheet (a dialog where there is no phone), as Search was.
 */
export function useEventsLayout(): EventsLayout {
  const wide = useMediaQuery(DESKTOP_QUERY);
  const mid = useMediaQuery(TABLET_QUERY);
  return wide ? 'wide' : mid ? 'mid' : 'narrow';
}

const RANGE_OPTIONS: readonly { value: RangePreset | 'any' | 'custom'; label: string }[] = [
  { value: 'any', label: 'Any time' },
  { value: '1h', label: 'Last hour' },
  { value: '24h', label: 'Last 24 hours' },
  { value: 'today', label: 'Today' },
  { value: 'yesterday', label: 'Yesterday' },
  { value: '7d', label: 'Last 7 days' },
  { value: '30d', label: 'Last 30 days' },
  { value: 'custom', label: 'Custom…' },
];

/** The camera kinds the contract names, for a server that cannot say which it holds (D16). */
const KNOWN_KINDS: readonly EventKind[] = [
  ...PROFILE_T_KINDS.map((kind) => ({ source: 'onvif_profile_t', kind, class: 'alarm' as const })),
  ...PROFILE_M_KINDS.map((kind) => ({ source: 'onvif_profile_m', kind, class: 'alarm' as const })),
];

/** No classes from the server yet: only the server's own events can be told from a detection. */
const NO_CLASSES: ReadonlyMap<string, EventClass> = new Map();
const NO_FILTER: FeedFilter = {};
const NO_DEVICES: readonly Device[] = [];
/** The search while the feed is the source: nothing to ask. */
const NOTHING: EventSearchState = { ...LIST_AS_IS, none: true };

/**
 * The chips of the chosen kinds, by their words: "Person, Camera analytics". Kinds one checkbox
 * stands for are one chip; two sources with the same words stay two chips.
 */
function typeChips(
  types: readonly string[],
  classes: ReadonlyMap<string, EventClass>,
): [string, string[]][] {
  const chips = new Map<string, { label: string; types: string[] }>();
  for (const type of types) {
    const dot = type.indexOf('.');
    const source = type.slice(0, dot);
    const kind = type.slice(dot + 1);
    const label = isCameraStatus(classes, source, kind)
      ? kindWords(kind)
      : `${kindWords(kind)}, ${kindGroupWords(source)}`;
    const key = `${label}\n${source}`;
    const chip = chips.get(key) ?? { label, types: [] };
    chip.types.push(type);
    chips.set(key, chip);
  }
  return [...chips.values()].map((chip) => [chip.label, chip.types]);
}

/** The words of a list: All events, Detections or the filter's name. */
function listWords(choice: FeedChoice, state: FeedState): string {
  if (state.saved !== null) return state.saved.name;
  if (filterIdOf(choice) !== null) return 'Filter';
  return state.filters.lists.builtIns.find((filter) => choiceOf(filter) === choice)?.name ?? choice;
}

/** Where the results come from (the seam E2's filters plug into). */
type Source =
  | { kind: 'wait' }
  | { kind: 'feed'; show: FeedShow; filter: FeedFilter; time: EventSearchState['range'] }
  | { kind: 'search'; state: EventSearchState };

/** Nothing to show yet (a view not read yet): the results' first load. */
const WAITING: EventSearch = {
  status: 'loading',
  stale: false,
  items: [],
  total: null,
  hasMore: false,
  capped: false,
  error: null,
  loadingMore: false,
  moreError: null,
  more: () => undefined,
  reload: () => undefined,
  refreshTop: () => undefined,
  fresh: new Set(),
};

/**
 * The Events page: the filters (All events, Detections and my saved filters) with the
 * selected one's editor, Search's conditions over it (time, cameras, source and kind), the
 * results, and the player (E-R2 to E-R5). A list as it is reads the feed under the filter; a
 * condition set makes it a search over the events-search route, the filter passed too. The list
 * and the conditions live in the address.
 */
export function EventsBrowser({
  path,
  devices: read,
}: {
  path: string;
  /** Null until they are read. */
  devices: readonly Device[] | null;
}) {
  const devices = read ?? NO_DEVICES;
  const permissions = usePermissions();
  const mayPlay = permissions.has('playback');
  const api = useApi();
  const zone = searchZone();
  const clock = useZoneClock();
  const now = useNow(60_000);
  const layout = useEventsLayout();
  const phone = useMediaQuery(PHONE_QUERY);

  // The list: the one the address names, else the one this user chose last (`useFeedState`).
  const parsed = useMemo(() => parseEvents(path), [path]);
  const [asked, setConditions] = useState<EventSearchState>(parsed.conditions);
  // The list the address names, shown without being remembered: only a list picked is (`chooseList`).
  const [addressList, setAddressList] = useState<FeedChoice | null>(parsed.list);
  // A new address (a link, the rail, Back) puts its list and its conditions in place.
  const [placed, setPlaced] = useState(path);
  if (placed !== path) {
    setPlaced(path);
    setConditions(parsed.conditions);
    setAddressList(parsed.list);
  }
  const feedState = useFeedState(true, addressList);
  const list: FeedChoice = feedState.choice;
  const show = showOf(list);
  const savedId = filterIdOf(list);
  const filters = feedState.filters;

  // The kinds and their classes, shared with Logs and the timeline.
  const listed = useEventKinds();
  const serverClasses = listed.settled && !listed.failed ? listed.classes : NO_CLASSES;
  // An older address may name what is not a detection: it goes, silently, as the server drops it.
  const conditions = useMemo(
    () => withoutDiagnostics(asked, serverClasses),
    [asked, serverClasses],
  );
  const { note } = listed;
  const kinds = useMemo<readonly EventKind[]>(
    () =>
      !listed.settled
        ? []
        : listed.failed || listed.kinds.length === 0
          ? KNOWN_KINDS
          : listed.kinds,
    [listed.settled, listed.failed, listed.kinds],
  );
  const classes = useMemo(() => classesOf(kinds), [kinds]);
  const asIs = isListAsIs(conditions);

  // The address says the list and its conditions; it is put in place, not added to the history.
  const addressKey = eventsHref(list, conditions);
  useEffect(() => {
    // After every change, and after the shell put an old address's redirect in place; never once
    // the address has left the page (a render that lands after a link to Live must not undo it).
    if (window.location.hash === addressKey) return;
    // The list and its search only: never the Notifications tab, nor another page.
    if (!/^#\/events(?:\?|$|\/rules)/.test(window.location.hash)) return;
    replaceAddress(addressKey);
  });

  const cameraNames = useMemo(
    () => new Map(devices.map((device) => [device.id, device.name])),
    [devices],
  );
  const cameraName = (id: string | null) =>
    id === null ? 'The server' : (cameraNames.get(id) ?? id);
  const sheetCameras = useMemo(
    () =>
      devices
        .filter((device) => device.kind === 'camera')
        .map((device) => ({ id: device.id, name: device.name })),
    [devices],
  );
  // The cameras Alerts and Detections keep to (the user's, as the Alerts page did); null until read.
  const cameraIds = useMemo(
    () => (read === null ? null : sheetCameras.map((camera) => camera.id)),
    [read, sheetCameras],
  );

  // The saved filter's id, passed with every reading: the feed's (`filter=`) and the search's.
  const listFilter = feedState.filter;
  const listFilterJson = JSON.stringify(listFilter);
  const withFilter = savedId === null ? {} : { filter: savedId };

  // Where the results come from: the feed under the filter for a list as it is; the
  // events search under the filter for the conditions. A filter waits for the list to be read.
  const source: Source =
    (savedId !== null && !filters.loaded) || (cameraIds === null && show !== 'all')
      ? { kind: 'wait' }
      : searchesNothing(conditions)
        ? { kind: 'search', state: { ...conditions, show, ...withFilter } }
        : asIs
          ? { kind: 'feed', show, filter: listFilter, time: 'any' }
          : { kind: 'search', state: { ...conditions, show, ...withFilter } };
  const sourceKey = `${source.kind}|${list}|${JSON.stringify(conditions)}|${listFilterJson}`;
  const feedResults = useFeedResults(
    source.kind === 'feed' ? source.show : show,
    source.kind === 'feed' ? source.filter : NO_FILTER,
    source.kind === 'feed' ? source.time : 'any',
    clock,
    source.kind === 'feed',
    // All events takes in the server's own events, as Search did; the others the user's cameras.
    source.kind === 'feed' && source.show !== 'all' ? cameraIds : null,
    mayPlay,
  );
  const searchJson = source.kind === 'search' ? JSON.stringify(source.state) : '';
  const searchState = useMemo<EventSearchState>(
    () => (searchJson === '' ? NOTHING : (JSON.parse(searchJson) as EventSearchState)),
    [searchJson],
  );
  const searchResults = useLiveSearch(
    api,
    searchState,
    zone,
    classes,
    note,
    source.kind === 'search',
    mayPlay,
  );
  const search =
    source.kind === 'feed' ? feedResults : source.kind === 'search' ? searchResults : WAITING;

  const [sheet, setSheet] = useState(false);
  // A wide screen edits the selected filter in the middle column, in place of the results.
  const [editingId, setEditingId] = useState<string | null>(null);
  // Edit list, and "+ New filter"'s draft, on the box only once saved.
  const [arranging, setArranging] = useState(false);
  const [drafting, setDrafting] = useState<SavedFilter | null>(null);
  const [sheetEditing, setSheetEditing] = useState<boolean | undefined>(undefined);
  // A phone edits in a full-screen sheet of its own, not inside Filters.
  const [phoneEditing, setPhoneEditing] = useState(false);
  const [choosingRange, setChoosingRange] = useState(false);
  const [open, setOpen] = useState(true);
  const [view_, setView] = useState<ResultsView>('grid');

  // The list is the base and the conditions an unsaved search over it (E-R3): another list keeps
  // them ("Person, Gate, Yesterday" stays from Alerts to Detections).
  const chooseList = (next: FeedChoice) => {
    setAddressList(null);
    feedState.choose(next);
  };
  // A filter just saved from the search holds its cameras and kinds now; only the time stays, as a
  // filter keeps what, and Time picks when.
  const chooseSaved = (next: FeedChoice) => {
    setAddressList(null);
    feedState.choose(next);
    setConditions({ ...LIST_AS_IS, range: conditions.range });
  };

  const chips = [
    ...conditions.cameras.map((id) => ({
      id: `camera:${id}`,
      label: cameraName(id),
      remove: () => {
        setConditions({
          ...conditions,
          cameras: conditions.cameras.filter((chosen) => chosen !== id),
        });
      },
    })),
    ...conditions.sources.map((one) => ({
      id: `source:${one}`,
      label: wholeSourceWords(one),
      remove: () => {
        setConditions({
          ...conditions,
          sources: conditions.sources.filter((chosen) => chosen !== one),
        });
      },
    })),
    ...typeChips(conditions.types, classes).map(([label, types]) => ({
      id: `type:${types.join(',')}`,
      label,
      remove: () => {
        setConditions({
          ...conditions,
          types: conditions.types.filter((chosen) => !types.includes(chosen)),
        });
      },
    })),
  ];
  // Every event type or every camera cleared counts as a filter too: it is not the default.
  const activeCount =
    chips.length + (conditions.none === true ? 1 : 0) + (conditions.noCameras === true ? 1 : 0);
  const clearFilters = () => {
    setConditions({
      ...conditions,
      cameras: [],
      sources: [],
      types: [],
      none: false,
      noCameras: false,
    });
  };

  const customRange = typeof conditions.range === 'string' ? null : conditions.range;
  const rangeWords = customRange
    ? `${formatDateWords(customRange.from, { timeZone: zone, year: false })}, ${formatClock(customRange.from, { timeZone: zone })} to ${formatDateWords(customRange.to, { timeZone: zone, year: false })}, ${formatClock(customRange.to, { timeZone: zone })}`
    : null;

  const timeSelect = (
    <Select
      label="Time"
      hideLabel={layout !== 'wide'}
      className={styles.eventsTime}
      options={RANGE_OPTIONS}
      value={typeof conditions.range === 'string' ? conditions.range : 'custom'}
      onChange={(event) => {
        if (event.target.value === 'custom') {
          setChoosingRange(true);
        } else {
          setConditions({
            ...conditions,
            range: event.target.value as RangePreset | 'any',
          });
        }
      }}
    />
  );

  const conditionsColumn = (inSheet: boolean, top?: ReactNode, conditionsShown = true) => (
    <SearchFilters
      cameras={devices}
      kinds={kinds}
      classes={classes}
      state={conditions}
      onChange={setConditions}
      sheet={inSheet}
      open={open}
      onOpenChange={setOpen}
      activeCount={activeCount}
      onClear={clearFilters}
      top={top}
      conditions={conditionsShown}
      headActions={
        layout === 'wide' ? <EditListToggle arranging={arranging} onArrange={setArranging} /> : null
      }
    />
  );

  // The selected filter (a built-in or one of mine) and its editor (E-R3: "a list and an editor,
  // not a select"); null while a filter is still being read.
  const selected =
    feedState.saved ??
    (savedId === null
      ? (filters.lists.builtIns.find((filter) => choiceOf(filter) === list) ?? null)
      : null);
  const editor = selected !== null && (
    <FilterEditor
      key={selected.id}
      filter={selected}
      cameras={sheetCameras}
      search={conditions}
      onSavedAs={(made) => {
        void filters.reload().then(() => {
          chooseSaved(filterChoice(made.id));
        });
      }}
      onChanged={() => {
        void filters.reload();
      }}
      onDeleted={() => {
        void filters.reload().then(() => {
          chooseList('detections');
        });
      }}
    />
  );

  // The filters, as a list with the selected one's editor under it.
  const lists = (
    <FilterColumn
      filters={filters}
      choice={list}
      onChoose={chooseList}
      editor={editor}
      cameraName={(id) => cameraName(id)}
      arranging={arranging}
      {...(layout === 'wide'
        ? {
            editingElsewhere: {
              id: drafting === null ? editingId : null,
              onEdit: (id: string | null) => {
                setDrafting(null);
                setEditingId(id);
              },
            },
            onNew: () => {
              setArranging(false);
              setDrafting(newFilterDraft(permissions.me));
            },
          }
        : {})}
    />
  );
  const edited =
    layout !== 'wide' ? null : (drafting ?? (selected?.id === editingId ? selected : null));
  const editingHere = edited !== null;

  const rangeLine = rangeWords !== null && (
    <p className={styles.eventsRangeWords}>
      {rangeWords}{' '}
      <Button
        variant="link"
        className={styles.eventsTouch}
        onClick={() => {
          setChoosingRange(true);
        }}
      >
        Change
      </Button>
    </p>
  );

  return (
    <>
      <ResultsColumns
        selectionKey={sourceKey}
        savedFilter={feedState.saved}
        editorPane={
          edited !== null ? (
            <div className={styles.eventsEditorPane}>
              <Button
                variant="link"
                onClick={() => {
                  setDrafting(null);
                  setEditingId(null);
                }}
              >
                Back to the results
              </Button>
              <FilterEditor
                key={drafting === null ? edited.id : 'new'}
                wide
                filter={edited}
                cameras={sheetCameras}
                search={conditions}
                onSavedAs={(made) => {
                  setDrafting(null);
                  void filters.reload().then(() => {
                    chooseSaved(filterChoice(made.id));
                    setEditingId(made.id);
                  });
                }}
                onChanged={() => {
                  void filters.reload();
                }}
                onDeleted={() => {
                  setEditingId(null);
                  void filters.reload().then(() => {
                    chooseList('detections');
                  });
                }}
              />
            </div>
          ) : null
        }
        search={search}
        layout={layout}
        zone={zone}
        now={now}
        clock={clock}
        cameraName={cameraName}
        devices={devices}
        show={show}
        noTypes={conditions.none === true}
        noCameras={conditions.noCameras === true}
        view={view_}
        left={
          layout === 'wide' && editingHere
            ? // While a filter is edited, the search's own conditions are put away: one camera list
              // on screen at a time (E2 review). The same column, so the same width and inset.
              conditionsColumn(false, <div className={styles.eventsColumnTop}>{lists}</div>, false)
            : layout === 'wide'
              ? conditionsColumn(
                  false,
                  <div className={styles.eventsColumnTop}>
                    {lists}
                    {timeSelect}
                    {rangeLine}
                  </div>,
                )
              : null
        }
        header={
          <div className={styles.eventsHeader}>
            {layout === 'wide' ? (
              <h2 className={styles.eventsTitle}>{listWords(list, feedState)}</h2>
            ) : (
              <div className={styles.eventsPicker} data-chips={phone || undefined}>
                <FeedPicker
                  choice={list}
                  onChoose={chooseList}
                  lists={filters.lists}
                  chips={phone}
                />
              </div>
            )}
            {layout !== 'wide' && timeSelect}
            {layout !== 'wide' && (
              <Button
                className={styles.eventsFilterButton}
                onClick={() => {
                  setSheet(true);
                }}
              >
                <Icon icon={ListFilter} />
                Filters
                {activeCount > 0 && <span className={styles.eventsFilterCount}>{activeCount}</span>}
              </Button>
            )}
            {layout !== 'narrow' && (
              <SegmentedControl
                label="Show results as"
                className={styles.eventsViewSwitch}
                options={[
                  { value: 'grid', label: <Icon icon={LayoutGrid} />, ariaLabel: 'Grid' },
                  { value: 'list', label: <Icon icon={List} />, ariaLabel: 'List' },
                ]}
                value={view_}
                onChange={setView}
              />
            )}
          </div>
        }
        chips={
          <>
            {layout !== 'wide' && rangeLine}
            {chips.length > 0 && (
              <ul className={styles.eventsChips} aria-label="Active filters">
                {chips.map((chip) => (
                  <li key={chip.id}>
                    <Chip label={chip.label} onRemove={chip.remove} />
                  </li>
                ))}
              </ul>
            )}
          </>
        }
      />
      {layout !== 'wide' && sheet && (
        <BottomSheet
          title="Filters"
          onClose={() => {
            setSheet(false);
          }}
        >
          <div className={styles.eventsSheetBody}>
            {conditionsColumn(
              true,
              selected !== null &&
                (phone ? (
                  <Button
                    variant="secondary"
                    className={styles.eventsTouch}
                    onClick={() => {
                      setSheet(false);
                      setPhoneEditing(true);
                    }}
                  >
                    Edit {selected.name}
                  </Button>
                ) : (
                  <EditorFold filter={selected} open={sheetEditing} onOpen={setSheetEditing}>
                    {editor}
                  </EditorFold>
                )),
            )}
          </div>
          <Button
            variant="primary"
            block
            className={styles.eventsTouch}
            onClick={() => {
              setSheet(false);
            }}
          >
            {search.total === null
              ? 'Show results'
              : `Show ${search.total.count.toLocaleString('en-US')}${search.total.more ? '+' : ''} ${search.total.count === 1 && !search.total.more ? 'result' : 'results'}`}
          </Button>
        </BottomSheet>
      )}
      {phone && phoneEditing && selected !== null && (
        <Modal
          title={selected.name}
          initialFocus="title"
          onClose={() => {
            setPhoneEditing(false);
          }}
        >
          <FilterEditor
            key={selected.id}
            inSheet
            filter={selected}
            cameras={sheetCameras}
            search={conditions}
            onSavedAs={(made) => {
              void filters.reload().then(() => {
                chooseSaved(filterChoice(made.id));
              });
            }}
            onChanged={() => {
              void filters.reload();
            }}
            onDeleted={() => {
              setPhoneEditing(false);
              void filters.reload().then(() => {
                chooseList('detections');
              });
            }}
          />
        </Modal>
      )}
      {choosingRange && (
        <CustomRange
          zone={zone}
          now={now}
          initial={customRange}
          onCancel={() => {
            setChoosingRange(false);
          }}
          onApply={(range) => {
            setChoosingRange(false);
            setConditions({ ...conditions, range });
          }}
        />
      )}
    </>
  );
}

interface ResultsColumnsProps {
  selectionKey: string;
  /** The filter being edited, in place of the results (a wide screen). */
  editorPane: ReactNode;
  /** The saved filter shown, for each result's "Why is this here?" and its pause. */
  savedFilter: SavedFilter | null;
  search: EventSearch;
  layout: EventsLayout;
  zone: string;
  now: number;
  clock: ZoneClock;
  cameraName: (id: string | null) => string;
  devices: readonly Device[];
  show: FeedShow;
  noTypes: boolean;
  noCameras: boolean;
  view: ResultsView;
  left: ReactNode;
  header: ReactNode;
  chips: ReactNode;
}

/**
 * The columns: the left one (wide), the results, and the player (E-R4, E-R5). On a wide and a mid
 * screen the selected result plays in the pane; on a narrow one a result opens the player's sheet.
 */
function ResultsColumns({
  selectionKey,
  editorPane,
  savedFilter,
  search,
  layout,
  zone,
  now,
  clock,
  cameraName,
  devices,
  show,
  noTypes,
  noCameras,
  view,
  left,
  header,
  chips,
}: ResultsColumnsProps) {
  const paned = layout !== 'narrow';
  // The results in the order they are shown: urgent alerts first, then each day, newest first.
  const shown = useMemo(
    () => daysOf(search.items, now, zone).flatMap((day) => day.hits),
    [search.items, now, zone],
  );
  const ids = useMemo(() => shown.map((hit) => hit.event.id), [shown]);
  // The results' column: Up and Down move the selection there. Nothing is selected while the
  // results shown are the last search's, dimmed until the new one lands.
  const resultsRegion = useRef<HTMLDivElement>(null);
  const { selectedId, select } = useSelection(
    ids,
    selectionKey,
    paned && !search.stale,
    resultsRegion,
  );
  const [opened, setOpened] = useState<EventHit | null>(null);
  const selected = paned ? (shown.find((hit) => hit.event.id === selectedId) ?? null) : opened;
  const neighbours = selected === null ? null : neighboursOf(shown, selected.event.id);
  const go = (hit: EventHit) => {
    if (paned) select(hit.event.id);
    else setOpened(hit);
  };
  const streamsOf = (hit: EventHit) =>
    devices.find((device) => device.id === hit.event.cameraId)?.streams;
  // On a phone (and a narrow screen) the results are a list; the grid is a wider screen's.
  const shownView = layout === 'narrow' ? 'list' : view;

  return (
    <div className={styles.eventsColumns} data-layout={layout}>
      {left !== null && <div className={styles.eventsLeft}>{left}</div>}
      <div className={styles.eventsResults} ref={resultsRegion}>
        {editorPane ?? (
          <>
            {header}
            {chips}
            <EventResults
              search={search}
              noTypes={noTypes}
              noCameras={noCameras}
              view={shownView}
              zone={zone}
              now={now}
              cameraName={cameraName}
              onOpen={go}
              tagOf={(hit) => kindTag(hit.event.source)}
              show={show}
              selectedId={paned ? selectedId : null}
            />
          </>
        )}
      </div>
      {paned && (
        <aside className={styles.eventsPane} aria-label="Player">
          {selected === null ? (
            // A first load shows the results' skeleton and nothing here (README rule 24).
            search.status === 'loading' ? null : (
              <p className={styles.eventsPaneEmpty}>Choose an event to play it.</p>
            )
          ) : (
            <QuickPlayer
              frame="pane"
              hit={selected}
              cameraName={cameraName(selected.event.cameraId)}
              tag={kindTag(selected.event.source)}
              streams={streamsOf(selected)}
              previous={neighbours?.earlier ?? null}
              next={neighbours?.later ?? null}
              onGo={go}
              onClose={() => undefined}
              details={
                <>
                  <EventDetails hit={selected} clock={clock} full />
                  {savedFilter !== null && (
                    <ResultFilterActions
                      eventId={selected.feedRow?.eventId ?? selected.event.id}
                      filter={savedFilter}
                      cameraName={(id) => cameraName(id)}
                    />
                  )}
                </>
              }
            />
          )}
        </aside>
      )}
      {!paned && selected !== null && (
        <QuickPlayer
          hit={selected}
          cameraName={cameraName(selected.event.cameraId)}
          tag={kindTag(selected.event.source)}
          streams={streamsOf(selected)}
          previous={neighbours?.earlier ?? null}
          next={neighbours?.later ?? null}
          onGo={go}
          onClose={() => {
            setOpened(null);
          }}
        />
      )}
    </div>
  );
}
