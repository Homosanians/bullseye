import { useTranslation } from 'react-i18next';
import { LayoutGrid, List } from 'lucide-react';
import {
  Suspense,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ComponentType,
  type ReactNode,
} from 'react';
import { createPortal } from 'react-dom';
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
import { Callout } from '../../components/Callout';
import { Modal } from '../../components/Modal';
import { Button } from '../../components/Button';
import { Chip } from '../../components/Chip';
import { Icon } from '../../components/Icon';
import { SegmentedControl } from '../../components/SegmentedControl';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { DESKTOP_QUERY, TABLET_QUERY } from '../../breakpoints';
import { classesOf, isCameraStatus } from '../../events/eventWords';
import { useEventKinds } from '../../events/useKindClasses';
import { filterChoice, filterIdOf, showOf, type FeedChoice } from '../../feed/feedChoice';
import { FeedPicker, choiceOf } from '../../feed/FeedPicker';
import { useFeedState, type FeedState } from '../../feed/useFeedState';
import { EditorPlace, useEditorHost } from './editorPlace';
import { EditListToggle, EditorFold, FilterColumn } from '../../filters/FilterColumn';
import {
  FilterEditor,
  namedFilterDraft,
  newFilterDraft,
  zoneFilterDraft,
  type FilterEditorHandle,
} from '../../filters/FilterEditor';
import { ResultFilterActions } from '../../filters/ResultFilterActions';
import {
  currentHash,
  navigate,
  parseRoute,
  replaceAddress,
  setNavigationGuard,
} from '../../navigation';
import { useNow } from '../useNow';
import { useZoneClock } from '../useZoneClock';
import type { ZoneClock } from '../zoneClock';
import { neighboursOf } from '../search/clipWindow';
import { TimeMenu, timeOfDayWords } from '../search/TimeMenu';
import { EventResults, ResultsSkeleton, daysOf, type ResultsView } from '../search/EventResults';
import { withoutRefused, type SearchRefusal } from '../search/searchRefusal';
import { QuickPlayer } from '../search/QuickPlayer';
import { SearchFilters } from '../search/SearchFilters';
import {
  asksModules,
  searchesNothing,
  moduleSearchOf,
  withModuleFields,
  withModuleSearch,
  withoutModules,
  type EventSearchState,
} from '../search/searchAddress';
import {
  SearchedModules,
  useModuleRanking,
  useModuleSearchFields,
} from '../../modules/ModuleSearchFilters';
import type { RankedHit, RankedResultsProps } from '../../modules/searchFilters';
import {
  kindGroupWords,
  kindTag,
  kindWords,
  wholeSourceWords,
  withoutDiagnostics,
} from '../search/searchWords';
import { searchZone } from '../search/searchZone';
import { useBoxFormat } from '../../time/boxTime';
import { rankedQueryOf, type EventSearch } from '../search/useEventSearch';
import { EventDetails } from './EventDetails';
import {
  LIST_AS_IS,
  editsFilter,
  eventsHref,
  isListAsIs,
  linkedEventOf,
  parseEvents,
  asksNewFilter,
  namedFilterOf,
  zoneFilterOf,
} from './eventsAddress';
import { useFeedResults, useLiveSearch } from './useEventsResults';
import { useLinkedEvent, type LinkRequest, type LinkedEvent } from './useLinkedEvent';
import { ownsArrows, useSelection } from './useSelection';
import styles from './events.module.css';

/** The page's three layouts, from the design system's widths (`breakpoints.ts`). */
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

/** The camera kinds the contract names, for a server that cannot say which it holds. */
const KNOWN_KINDS: readonly EventKind[] = [
  ...PROFILE_T_KINDS.map((kind) => ({ source: 'onvif_profile_t', kind, class: 'alarm' as const })),
  ...PROFILE_M_KINDS.map((kind) => ({ source: 'onvif_profile_m', kind, class: 'alarm' as const })),
];

/** No classes from the server yet: only the server's own events can be told from a detection. */
const NO_CLASSES: ReadonlyMap<string, EventClass> = new Map();
const NO_FILTER: FeedFilter = {};
const NO_DEVICES: readonly Device[] = [];
/** A notice's event the box no longer keeps (or that is not the user's: it answers both alike). */ const GONE_WORDS =
  'This event is no longer kept.';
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

/** The conditions with no hours: every hour of the days. */
function withoutTimeOfDay(conditions: EventSearchState): EventSearchState {
  const rest = { ...conditions };
  delete rest.timeOfDay;
  return rest;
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
  | { kind: 'ranked' }
  | { kind: 'feed'; show: FeedShow; filter: FeedFilter; time: EventSearchState['range'] }
  | { kind: 'search'; state: EventSearchState };

/** Nothing to show yet (a view not read yet): the results' first load. */
const WAITING: EventSearch = {
  status: 'loading',
  stale: false,
  items: [],
  total: null,
  hasMore: false,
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
 * results, and the player. A list as it is reads the feed under the filter; a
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
  // The box's zone: every day of the search (Today, the days of the time menu, the day headings) is its day.
  const zone = useBoxFormat()?.zone ?? searchZone();
  const clock = useZoneClock();
  const now = useNow(60_000);
  const { t } = useTranslation('core');
  const layout = useEventsLayout();
  const phone = useMediaQuery(PHONE_QUERY);

  // The list: the one the address names, else the one this user chose last (`useFeedState`).
  const parsed = useMemo(() => parseEvents(path), [path]);
  const [asked, setConditions] = useState<EventSearchState>(parsed.conditions);
  // The list the address names, shown without being remembered: only a list picked is (`chooseList`).
  const [addressList, setAddressList] = useState<FeedChoice | null>(parsed.list);
  // A new address (a link, the rail, Back) puts its list and its conditions in place.
  const [placed, setPlaced] = useState(path);
  // A notice's event (`?event=<id>`), playing whatever list is shown until another is chosen. The
  // address is put back to the list's own at once (below), so the link is held here, not read from it.
  const [link, setLink] = useState<LinkRequest | null>(() => {
    const id = linkedEventOf(path);
    return id === null ? null : { id };
  });
  // "+ New filter"'s draft, on the box only once saved; one asked for from another page (a zone, a
  // vehicle, a person) comes with what it is for chosen, held here like a link.
  const [drafting, setDrafting] = useState<Drafting | null>(() => draftOf(path, permissions.me));
  // The filter being edited, one for every width, so that a tablet that is turned goes on with it and
  // one that was closed stays closed: in the middle column of a wide screen, in place of the results,
  // and in a dialog of its own elsewhere. An address may ask for it (`filterEditHref`).
  const [editingId, setEditingId] = useState<string | null>(() =>
    editsFilter(path) ? filterIdOf(parsed.list ?? 'all') : null,
  );
  if (placed !== path) {
    setPlaced(path);
    setConditions(parsed.conditions);
    setAddressList(parsed.list);
    const asked = linkedEventOf(path);
    if (asked !== null) setLink({ id: asked });
    const draft = draftOf(path, permissions.me);
    if (draft !== null) {
      setDrafting(draft);
      setEditingId(null);
    }
    if (editsFilter(path)) {
      setDrafting(null);
      setEditingId(filterIdOf(parsed.list ?? 'all'));
    }
  }
  const linked = useLinkedEvent(api, link);
  const feedState = useFeedState(true, addressList);
  const list: FeedChoice = feedState.choice;
  const show = showOf(list);
  const savedId = filterIdOf(list);
  const filters = feedState.filters;

  // The kinds and their classes, shared with Logs and the timeline.
  const listed = useEventKinds();
  const serverClasses = listed.settled && !listed.failed ? listed.classes : NO_CLASSES;
  // An older address may name what is not a detection: it goes, silently, as the server drops it.
  // A module's part (a plate, its lists) is asked only while a module that draws it is on.
  // Each field of it is asked only while the module that owns it is on.
  const moduleFields = useModuleSearchFields();
  const conditions = useMemo<EventSearchState>(() => {
    const searched = withoutDiagnostics(asked, serverClasses);
    return asksModules(searched) ? withModuleFields(searched, moduleFields) : searched;
  }, [asked, serverClasses, moduleFields]);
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
  // A module's part stays in the address while no module that asks it is on (or before the modules
  // are read): a link with a sentence or a plate keeps it.
  const addressKey = eventsHref(list, withModuleSearch(conditions, moduleSearchOf(asked)));
  useEffect(() => {
    // After every change, and after the shell put an old address's redirect in place; never once
    // the address has left the page (a render that lands after a link to Live must not undo it).
    if (currentHash() === addressKey) return;
    // The list and its search only: never the Notifications tab, nor another page.
    if (!/^#\/events(?:\?|$|\/rules)/.test(currentHash())) return;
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

  // A module that ranks this search (a sentence, a saved filter's attributes) shows its own results,
  // best first, one per object, in place of the newest-first ones.
  const rankingFilter =
    feedState.saved ??
    (savedId === null
      ? (filters.lists.builtIns.find((filter) => choiceOf(filter) === list) ?? null)
      : null);
  const moduleSearch = useMemo(() => moduleSearchOf(conditions), [conditions]);
  const Ranked = useModuleRanking(moduleSearch, rankingFilter);
  const [rankedHits, setRankedHits] = useState<readonly RankedHit[]>([]);
  const rankedItems = useMemo(() => rankedHits.map((one) => one.hit), [rankedHits]);

  // The saved filter's id, passed with every reading: the feed's (`filter=`) and the search's.
  const listFilter = feedState.filter;
  const listFilterJson = JSON.stringify(listFilter);
  const withFilter = savedId === null ? {} : { filter: savedId };

  // Where the results come from: the feed under the filter for a list as it is; the
  // events search under the filter for the conditions. A filter waits for the list to be read.
  const source: Source =
    (savedId !== null && !filters.loaded) || (cameraIds === null && show !== 'all')
      ? { kind: 'wait' }
      : Ranked !== null && !searchesNothing(conditions)
        ? { kind: 'ranked' }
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
    searchState,
    zone,
    classes,
    note,
    source.kind === 'search',
    mayPlay,
  );
  const search =
    source.kind === 'feed'
      ? feedResults
      : source.kind === 'search'
        ? searchResults
        : source.kind === 'ranked'
          ? { ...WAITING, status: 'ready' as const, items: rankedItems }
          : WAITING;
  // Asked again only when its words change (`RankedResults` keys its request by them).
  const rankedQuery = rankedQueryOf(
    savedId === null ? conditions : { ...conditions, filter: savedId },
    now,
    zone,
  );

  const [sheet, setSheet] = useState(false);
  // Edit list; "+ New filter"'s draft is held above.
  const [arranging, setArranging] = useState(false);
  const [sheetEditing, setSheetEditing] = useState<boolean | undefined>(undefined);
  const [open, setOpen] = useState(true);
  const [view_, setView] = useState<ResultsView>('grid');

  // The one editor on screen, whichever place it stands in. What closes it or puts another in its
  // place goes through it, so that what a person changed is never dropped without a question.
  const editorOpen = useRef<FilterEditorHandle>(null);
  const [editorTouched, setEditorTouched] = useState(false);
  const leaveEditor = (go: () => void) => {
    if (editorOpen.current === null) go();
    else editorOpen.current.leave('close', go);
  };
  // Whether an address leaves the editor where it is: this page, with no other filter to open, and the
  // same list (a new filter stays open over any).
  const keepsEditor = useRef<(to: string) => boolean>(() => false);
  useEffect(() => {
    keepsEditor.current = (to) => {
      const { areaId, path: next } = parseRoute(to);
      return (
        areaId === 'events' &&
        (next === '' || next.startsWith('?')) &&
        !editsFilter(next) &&
        draftOf(next, null) === null &&
        (drafting !== null || parseEvents(next).list === list)
      );
    };
  });
  // Another address (a link, the rail, the browser's Back) and closing the tab ask too.
  useEffect(() => {
    setNavigationGuard({
      allow: (to) => {
        const editor = editorOpen.current;
        if (editor === null || !editor.touched() || keepsEditor.current(to)) return true;
        editor.leave('page', () => {
          navigate(to, { force: true });
        });
        return false;
      },
      dirty: () => editorOpen.current?.touched() ?? false,
    });
    return () => {
      setNavigationGuard(null);
    };
  }, []);

  // The list is the base and the conditions an unsaved search over it: another list keeps
  // them (a search such as "Person, Gate, Yesterday" stays from Alerts to Detections).
  const putList = (next: FeedChoice) => {
    if (next !== list) setEditingId(null);
    setAddressList(null);
    setLink(null);
    feedState.choose(next);
  };
  const chooseList = (next: FeedChoice) => {
    const choose = () => {
      putList(next);
    };
    // The row of the filter being edited keeps its editor, and a new filter stays open over any.
    if (next === list || drafting !== null) choose();
    else leaveEditor(choose);
  };
  // A filter just saved from the search holds its cameras and kinds now; only the time stays (the
  // range and the hours), as a filter keeps what, and Time picks when.
  const chooseSaved = (next: FeedChoice) => {
    setEditingId(null);
    setAddressList(null);
    setLink(null);
    feedState.choose(next);
    setConditions({
      ...LIST_AS_IS,
      range: conditions.range,
      ...(conditions.timeOfDay === undefined ? {} : { timeOfDay: conditions.timeOfDay }),
    });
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
    // "Every day, 20:00 to 02:30": the hours over the days, chosen in the time menu.
    ...(conditions.timeOfDay === undefined
      ? []
      : [
          {
            id: 'time-of-day',
            label: timeOfDayWords(conditions.timeOfDay, t),
            remove: () => {
              setConditions(withoutTimeOfDay(conditions));
            },
          },
        ]),
  ];
  // Every event type or every camera cleared counts as a filter too: it is not the default.
  const activeCount =
    chips.length +
    (conditions.none === true ? 1 : 0) +
    (conditions.noCameras === true ? 1 : 0) +
    ((conditions.text ?? '') === '' ? 0 : 1) +
    ((conditions.lists ?? []).length === 0 ? 0 : 1) +
    ((conditions.people ?? []).length === 0 ? 0 : 1) +
    (conditions.unknownFaces === true ? 1 : 0) +
    ((conditions.describe ?? '') === '' ? 0 : 1) +
    ((conditions.similar ?? '') === '' ? 0 : 1);
  const clearFilters = () => {
    setConditions({
      ...withoutModules(withoutTimeOfDay(conditions)),
      cameras: [],
      sources: [],
      types: [],
      none: false,
      noCameras: false,
    });
  };

  const timeSelect = (
    <TimeMenu
      zone={zone}
      now={now}
      range={conditions.range}
      hideLabel={layout !== 'wide'}
      className={styles.eventsTime}
      {...(conditions.timeOfDay === undefined ? {} : { timeOfDay: conditions.timeOfDay })}
      onChange={({ range, timeOfDay }) => {
        // The range and the hours come together: one Show applies both.
        const rest = withoutTimeOfDay(conditions);
        setConditions(timeOfDay === undefined ? { ...rest, range } : { ...rest, range, timeOfDay });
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

  // The selected filter (a built-in or one of mine) and its editor ("a list and an editor,
  // not a select"); null while a filter is still being read.
  const selected =
    feedState.saved ??
    (savedId === null
      ? (filters.lists.builtIns.find((filter) => choiceOf(filter) === list) ?? null)
      : null);
  // Left before the filters are read again, or it would be said for a moment that it is gone.
  const onDeleted = () => {
    putList('detections');
    void filters.reload();
  };
  // Only the filter that was asked for: one that is gone has another list in its place.
  const found = selected?.id === editingId ? selected : null;
  // Deleted elsewhere while it holds changes: its editor goes on with them, as the filter was last read.
  const [lastEdited, setLastEdited] = useState<SavedFilter | null>(null);
  const lost =
    editorTouched &&
    drafting === null &&
    lastEdited !== null &&
    (editingId === null ? sheet : editingId === lastEdited.id) &&
    filters.loaded &&
    filters.find(lastEdited.id) === null
      ? lastEdited
      : null;
  // One changed in the tablet's Filters sheet has no row there any more: it goes on in a dialog.
  if (lost !== null && editingId === null) {
    setEditingId(lost.id);
    setSheet(false);
  }
  const editing = lost ?? found;
  // The editor under the selected filter in a tablet's Filters sheet, where no other is open.
  const folded =
    sheet && drafting === null && editing === null && selected !== null
      ? (sheetEditing ?? selected.builtIn === null)
      : false;
  const foldFits = layout !== 'wide' && !phone;
  // A turned tablet has no such sheet: a filter changed in it goes on as the one being edited, and one
  // nobody changed goes with the sheet.
  const [foldFitted, setFoldFitted] = useState(foldFits);
  if (foldFitted !== foldFits) {
    setFoldFitted(foldFits);
    if (folded && !foldFits && editorTouched) {
      setEditingId(selected?.id ?? null);
      setSheet(false);
    }
  }
  const edited = drafting?.filter ?? editing ?? (folded && foldFits ? selected : null);
  if (drafting === null && edited !== null && edited !== lastEdited) setLastEdited(edited);
  const editorPlace =
    drafting === null && editing === null ? 'fold' : layout === 'wide' ? 'column' : 'dialog';
  const editorHost = useEditorHost();
  const editor =
    edited !== null &&
    createPortal(
      <FilterEditor
        ref={editorOpen}
        onTouched={setEditorTouched}
        key={drafting === null ? edited.id : `new:${edited.created}`}
        place={editorPlace}
        filter={edited}
        deleted={lost !== null}
        notifyMe={drafting?.notifyMe ?? false}
        cameras={sheetCameras}
        search={conditions}
        onSavedAs={(made) => {
          setDrafting(null);
          void filters.reload().then(() => {
            chooseSaved(filterChoice(made.id));
            // The copy is edited where its filter was; a new filter's dialog and the sheet show its results.
            if (editorPlace === 'column' || editing !== null) setEditingId(made.id);
          });
        }}
        onChanged={() => {
          void filters.reload();
        }}
        onDeleted={onDeleted}
      />,
      editorHost,
    );

  const draftNew = () => {
    leaveEditor(() => {
      setArranging(false);
      setEditingId(null);
      setDrafting({ filter: newFilterDraft(permissions.me), notifyMe: false });
    });
  };
  const closeEditor = () => {
    leaveEditor(() => {
      setDrafting(null);
      setEditingId(null);
    });
  };
  const closeSheet = () => {
    leaveEditor(() => {
      setSheet(false);
    });
  };

  // The filters, as a list with the selected one's editor under it.
  const lists = (
    <FilterColumn
      filters={filters}
      choice={list}
      onChoose={chooseList}
      cameraName={(id) => cameraName(id)}
      arranging={arranging}
      {...(layout === 'wide'
        ? {
            editingElsewhere: {
              id: drafting === null ? editingId : null,
              onEdit: (filter: SavedFilter | null) => {
                leaveEditor(() => {
                  if (filter !== null && choiceOf(filter) !== list) putList(choiceOf(filter));
                  setDrafting(null);
                  setEditingId(filter?.id ?? null);
                });
              },
            },
            onNew: draftNew,
          }
        : {})}
    />
  );
  const editingHere = layout === 'wide' && (drafting !== null || editing !== null);

  return (
    <SearchedModules.Provider value={moduleSearch}>
      <ResultsColumns
        selectionKey={sourceKey}
        onClearRefused={() => {
          setConditions(withModuleSearch(conditions, withoutRefused(moduleSearch)));
        }}
        savedFilter={feedState.saved}
        editorPane={
          editingHere ? (
            <div className={styles.eventsEditorPane}>
              <Button variant="link" onClick={closeEditor}>
                Back to the results
              </Button>
              <EditorPlace host={editorHost} />
            </div>
          ) : null
        }
        search={search}
        ranked={
          source.kind === 'ranked' && Ranked !== null
            ? {
                Results: Ranked,
                search: moduleSearch,
                onSearchChange: (next) => {
                  setConditions(withModuleSearch(conditions, next));
                },
                query: rankedQuery,
                mayPlay,
                onShown: setRankedHits,
                shown: rankedHits,
              }
            : null
        }
        linked={linked}
        onLinkedDone={() => {
          setLink(null);
        }}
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
          editingHere
            ? // While a filter is edited, the search's own conditions are put away: one camera list
              // on screen at a time. The same column, so the same width and inset.
              conditionsColumn(false, <div className={styles.eventsColumnTop}>{lists}</div>, false)
            : layout === 'wide'
              ? conditionsColumn(
                  false,
                  <div className={styles.eventsColumnTop}>
                    {lists}
                    {timeSelect}
                  </div>,
                )
              : null
        }
        header={
          <div className={styles.eventsHeader}>
            {layout === 'wide' ? (
              <h2 className={styles.eventsTitle}>{listWords(list, feedState)}</h2>
            ) : (
              <div className={styles.eventsPicker}>
                {/* One filter control on the line: the conditions open from
                    the saved filters' menu, never from a second Filters button. */}
                <FeedPicker
                  choice={list}
                  onChoose={chooseList}
                  lists={filters.lists}
                  onNew={draftNew}
                  conditions={{
                    count: activeCount,
                    onOpen: () => {
                      setSheet(true);
                    },
                  }}
                />
              </div>
            )}
            {layout !== 'wide' && timeSelect}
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
            {addressList !== null && feedState.gone && (
              <div role="status" className={styles.eventsGone}>
                <Callout>{t('notificationRows.notListed')}</Callout>
              </div>
            )}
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
        <BottomSheet title="Filters" onClose={closeSheet}>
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
                      setEditingId(selected.id);
                    }}
                  >
                    Edit {selected.name}
                  </Button>
                ) : (
                  <EditorFold
                    filter={selected}
                    open={sheetEditing}
                    onOpen={(open) => {
                      leaveEditor(() => {
                        setSheetEditing(open);
                      });
                    }}
                  >
                    <EditorPlace host={editorHost} />
                  </EditorFold>
                )),
            )}
          </div>
          <Button variant="primary" block className={styles.eventsTouch} onClick={closeSheet}>
            {search.total === null
              ? 'Show results'
              : `Show ${search.total.count.toLocaleString('en-US')}${search.total.more ? '+' : ''} ${search.total.count === 1 && !search.total.more ? 'result' : 'results'}`}
          </Button>
        </BottomSheet>
      )}
      {layout !== 'wide' && editing !== null && (
        <Modal title={editing.name} initialFocus="title" onClose={closeEditor}>
          <EditorPlace host={editorHost} />
        </Modal>
      )}
      {layout !== 'wide' && drafting !== null && (
        // A new filter, from the picker or asked for from elsewhere: a screen with no editor column
        // edits it in a dialog of its own, as a phone edits a filter.
        <Modal title={t('filters.newFilter')} initialFocus="title" onClose={closeEditor}>
          <EditorPlace host={editorHost} />
        </Modal>
      )}
      {/* After the dialogs: a question the editor asks opens over the one it stands in. */}
      {editor}
    </SearchedModules.Provider>
  );
}

type RankedSlot = Pick<
  RankedResultsProps,
  'search' | 'onSearchChange' | 'query' | 'mayPlay' | 'onShown'
> & { Results: ComponentType<RankedResultsProps>; shown: readonly RankedHit[] };

interface ResultsColumnsProps {
  selectionKey: string;
  /** The filter being edited, in place of the results (a wide screen). */
  editorPane: ReactNode;
  /** The saved filter shown, for each result's "Why is this here?" and its pause. */
  savedFilter: SavedFilter | null;
  search: EventSearch;
  /**
   * A module's ranked results, drawn in place of the newest-first ones: `search.items` are then its
   * results as it shows them, best first, and the selection and the player follow that order.
   */
  ranked: RankedSlot | null;
  /** A notice's event (`?event=<id>`): it plays until another result is chosen. */
  linked: LinkedEvent | null;
  /** Takes out of the search what Bullseye refused to search by (a plate it cannot search). */
  onClearRefused: (refused: SearchRefusal) => void;
  /** The link has been followed or put away: the results' own selection again. */
  onLinkedDone: () => void;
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

/** A new filter being made, and whether it starts with Notify me on. */
interface Drafting {
  filter: SavedFilter;
  notifyMe: boolean;
}

/** The new filter an address asks for; null for none. */
function draftOf(path: string, me: { id: string } | null): Drafting | null {
  const zone = zoneFilterOf(path);
  if (zone !== null) return { filter: zoneFilterDraft(me, zone), notifyMe: false };
  if (asksNewFilter(path)) return { filter: newFilterDraft(me), notifyMe: true };
  const thing = namedFilterOf(path);
  return thing === null ? null : { filter: namedFilterDraft(me, thing), notifyMe: true };
}

/**
 * The columns: the left one (wide), the results, and the player. On a wide and a mid
 * screen the selected result plays in the pane; on a narrow one a result opens the player's sheet.
 */
function ResultsColumns({
  selectionKey,
  editorPane,
  savedFilter,
  search,
  ranked,
  linked,
  onClearRefused,
  onLinkedDone,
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
  // Ranked results keep their own order: best first, never regrouped by day.
  const shown = useMemo(
    () =>
      ranked !== null
        ? [...search.items]
        : daysOf(search.items, now, zone).flatMap((day) => day.hits),
    [ranked, search.items, now, zone],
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
  // Another search (a link from the player's own details) shows its results: the phone's sheet goes.
  const [openedIn, setOpenedIn] = useState(selectionKey);
  if (openedIn !== selectionKey) {
    setOpenedIn(selectionKey);
    setOpened(null);
  }

  // A notice's event: once the results list it, it is selected (or opened) as any result is, its
  // row and its feed actions with it; until then the one read by its id plays. A feed row's id is
  // its own, so the event is found by the row's event.
  const linkedListed =
    linked === null || search.stale
      ? undefined
      : shown.find(
          (hit) => (hit.feedRow === undefined ? hit.event.id : hit.feedRow.eventId) === linked.id,
        );
  const linkedHit = linked?.state === 'found' ? linked.hit : null;
  // The link holds until the viewer moves on (a result, Up or Down, another list), whatever new
  // list or search lands meanwhile; a link that could not be read is let go.
  const linkedRowId = linkedListed?.event.id ?? null;
  const failed = linked?.state === 'failed';
  useEffect(() => {
    if (failed) onLinkedDone();
    // `onLinkedDone` is new each render; the link moves on its own state alone.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [failed]);
  // Its row, once listed, comes into view as a selected one does.
  useEffect(() => {
    if (!paned || linkedRowId === null) return;
    const row = [
      ...(resultsRegion.current?.querySelectorAll<HTMLElement>('[data-event-id]') ?? []),
    ].find((element) => element.dataset.eventId === linkedRowId);
    if (row !== undefined && typeof row.scrollIntoView === 'function') {
      row.scrollIntoView({ block: 'nearest' });
    }
  }, [paned, linkedRowId]);
  // Up and Down go on from the linked row, or from the newest when the list does not hold it,
  // under the same guards as the results' own keys (`useSelection`), which this one goes before.
  const latestLink = useRef({ ids, linkedRowId, select, onLinkedDone });
  useEffect(() => {
    latestLink.current = { ids, linkedRowId, select, onLinkedDone };
  });
  const linkedOn = linked !== null && paned;
  useEffect(() => {
    const root = resultsRegion.current;
    if (!linkedOn || root === null) return;
    function onKeyDown(event: KeyboardEvent) {
      if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
      if (event.defaultPrevented || event.altKey || event.ctrlKey || event.metaKey) return;
      if (ownsArrows(event.target)) return;
      if (document.querySelector('[aria-modal="true"]')) return;
      const { ids: now, linkedRowId: at, select: choose, onLinkedDone: done } = latestLink.current;
      const index = at === null ? -1 : now.indexOf(at);
      const next =
        index < 0
          ? now[0]
          : event.key === 'ArrowDown'
            ? now[Math.min(index + 1, now.length - 1)]
            : now[Math.max(index - 1, 0)];
      if (next === undefined) return;
      event.preventDefault();
      choose(next);
      done();
      root
        ?.querySelector<HTMLElement>(
          `[data-event-id="${CSS.escape(next)}"] button, [data-event-id="${CSS.escape(next)}"] a[href]`,
        )
        ?.focus({ preventScroll: true });
    }
    // In the capture phase: before the results' own keys, which then find it handled.
    root.addEventListener('keydown', onKeyDown, true);
    return () => {
      root.removeEventListener('keydown', onKeyDown, true);
    };
  }, [linkedOn]);

  const selected =
    linked !== null
      ? (linkedListed ?? linkedHit)
      : paned
        ? (shown.find((hit) => hit.event.id === selectedId) ?? null)
        : opened;
  const neighbours = selected === null ? null : neighboursOf(shown, selected.event.id);
  // A module's own result (a scene) says what it is in the module's words, not as a detector's event.
  const words =
    selected === null || ranked === null
      ? undefined
      : ranked.shown.find((one) => one.hit.event.id === selected.event.id);
  const what = words?.what === undefined ? {} : { what: words.what };
  const played = words?.play ?? selected;
  const length = words?.length === undefined ? {} : { length: words.length };
  const go = (hit: EventHit) => {
    if (linked !== null) onLinkedDone();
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
            {!paned && linked?.state === 'gone' && linkedListed === undefined && (
              <div role="status">
                <Callout>{GONE_WORDS}</Callout>
              </div>
            )}
            {ranked !== null ? (
              // A module's results load when first asked (smart search's `ranked.tsx`).
              <Suspense fallback={<ResultsSkeleton view={shownView} />}>
                <ranked.Results
                  search={ranked.search}
                  onSearchChange={ranked.onSearchChange}
                  query={ranked.query}
                  view={shownView}
                  cameraName={(id) => cameraName(id)}
                  mayPlay={ranked.mayPlay}
                  selectedId={!paned ? null : linked === null ? selectedId : linkedRowId}
                  onOpen={go}
                  onShown={ranked.onShown}
                />
              </Suspense>
            ) : (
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
                selectedId={!paned ? null : linked === null ? selectedId : linkedRowId}
                onClearRefused={onClearRefused}
              />
            )}
          </>
        )}
      </div>
      {paned && (
        <aside className={styles.eventsPane} aria-label="Player">
          {linkedListed === undefined && linked?.state === 'loading' ? null : linkedListed ===
              undefined && linked?.state === 'gone' ? (
            <p className={styles.eventsPaneEmpty} role="status">
              {GONE_WORDS}
            </p>
          ) : selected === null ? (
            // A first load shows the results' skeleton and nothing here (README rule 24).
            search.status === 'loading' ? null : (
              <p className={styles.eventsPaneEmpty}>Choose an event to play it.</p>
            )
          ) : (
            <QuickPlayer
              frame="pane"
              hit={played ?? selected}
              {...what}
              cameraName={cameraName(selected.event.cameraId)}
              tag={kindTag(selected.event.source)}
              streams={streamsOf(selected)}
              previous={neighbours?.earlier ?? null}
              next={neighbours?.later ?? null}
              onGo={go}
              onClose={() => undefined}
              details={
                <>
                  <EventDetails hit={selected} clock={clock} full {...what} {...length} />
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
          hit={played ?? selected}
          cameraName={cameraName(selected.event.cameraId)}
          tag={kindTag(selected.event.source)}
          streams={streamsOf(selected)}
          previous={neighbours?.earlier ?? null}
          next={neighbours?.later ?? null}
          onGo={go}
          onClose={() => {
            if (linked !== null) onLinkedDone();
            setOpened(null);
          }}
          // The sheet's title says the rest; a module's read (and its Add to list) is under the player.
          {...what}
          details={<EventDetails hit={selected} clock={clock} full={false} {...what} {...length} />}
        />
      )}
    </div>
  );
}
