import { LayoutGrid, List, ListFilter } from 'lucide-react';
import { useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import {
  PROFILE_M_KINDS,
  PROFILE_T_KINDS,
  type BoxEventModel,
  type Device,
  type EventHit,
  type EventClass,
  type EventKind,
} from '../api/types';
import { DESKTOP_QUERY, TABLET_QUERY } from '../breakpoints';
import { BottomSheet } from '../components/BottomSheet';
import { Button } from '../components/Button';
import { Chip } from '../components/Chip';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { useMediaQuery } from '../components/useMediaQuery';
import { replaceAddress } from '../navigation';
import { formatClock, formatDateWords } from '../time/boxTime';
import type { ScreenProps } from './areas';
import { useEventStream } from './logsData';
import { QuickPlayer } from './search/QuickPlayer';
import { neighboursOf } from './search/clipWindow';
import { CustomRange } from './search/CustomRange';
import { EventResults, type ResultsView } from './search/EventResults';
import { SearchFilters } from './search/SearchFilters';
import {
  parseSearch,
  searchHref,
  type EventSearchState,
  type FootageSearchState,
  type RangePreset,
} from './search/searchAddress';
import {
  kindGroupWords,
  kindTag,
  kindWords,
  wholeSourceWords,
  withoutDiagnostics,
} from './search/searchWords';
import { classesOf, isCameraStatus } from '../events/eventWords';
import { useEventKinds } from '../events/useKindClasses';
import { searchZone } from './search/searchZone';
import { countsAsNew, eventMatches, useEventSearch } from './search/useEventSearch';
import styles from './search/search.module.css';
import { useNow } from './useNow';

const RANGE_OPTIONS: readonly { value: RangePreset | 'custom'; label: string }[] = [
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

/** An event that came on the socket after the search, for the new-results banner. */
interface Arrival {
  source: string;
  kind: string;
}

/** No classes from the server yet: only the server's own events can be told from a detection. */
const NO_CLASSES: ReadonlyMap<string, EventClass> = new Map();

/**
 * The chips of the chosen kinds, by their words: "Person · Camera analytics". Kinds one checkbox
 * stands for (two of the camera's services telling one picture problem) are one chip. Two sources
 * with the same words stay two chips.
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
    // A camera kind not known as an alarm yet (an old address, before the server has classed its
    // kinds) is said without a group: it may be a status report, which the server will drop.
    const label = isCameraStatus(classes, source, kind)
      ? kindWords(kind)
      : `${kindWords(kind)} · ${kindGroupWords(source)}`;
    const key = `${label}\n${source}`;
    const chip = chips.get(key) ?? { label, types: [] };
    chip.types.push(type);
    chips.set(key, chip);
  }
  return [...chips.values()].map((chip) => [chip.label, chip.types]);
}

/** The events search: filters by time, camera, source and kind, and results that open footage at their time. */
export function Search({ path }: ScreenProps) {
  const api = useApi();
  const zone = searchZone();
  const now = useNow(60_000);
  const desktop = useMediaQuery(DESKTOP_QUERY);
  const tablet = useMediaQuery(TABLET_QUERY);
  const wide = desktop || tablet;

  // The Footage tab is Task 8's. Until then the screen is the events search whatever `tab` says;
  // the footage state is held so that it survives a round trip through the address.
  const [asked, setState] = useState<EventSearchState>(() => parseSearch(path).events);
  // The kinds and their classes, shared with Logs and the timeline; a kind met without a class
  // (a new vendor topic in a result or on the socket) asks the server again, once.
  const listed = useEventKinds();
  // An older address may name what is not a detection (the server's own events; a camera status
  // kind, once the server has classed the kinds): it is dropped from the search, the chips and
  // the address, silently, as the server drops it.
  const serverClasses = listed.settled && !listed.failed ? listed.classes : NO_CLASSES;
  const state = useMemo(() => withoutDiagnostics(asked, serverClasses), [asked, serverClasses]);
  const footage = useRef<FootageSearchState>(parseSearch(path).footage);
  const addressKey = searchHref({ tab: 'events', events: state });
  const addressSeen = useRef(searchHref({ tab: 'events', events: parseSearch(path).events }));
  const lastPath = useRef(path);
  useEffect(() => {
    // A new address from outside (a link, the rail, Back) replaces the state.
    if (lastPath.current === path) return;
    lastPath.current = path;
    const parsed = parseSearch(path);
    footage.current = parsed.footage;
    setState(parsed.events);
  }, [path]);
  useEffect(() => {
    if (addressSeen.current === addressKey) return;
    addressSeen.current = addressKey;
    replaceAddress(addressKey);
  }, [addressKey]);

  const [devices, setDevices] = useState<Device[]>([]);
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
  useEffect(() => {
    let current = true;
    api.listDevices().then(
      (list) => {
        if (current) setDevices(list);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);
  const cameraNames = useMemo(
    () => new Map(devices.map((device) => [device.id, device.name])),
    [devices],
  );
  const cameraName = (id: string | null) =>
    id === null ? 'The server' : (cameraNames.get(id) ?? id);
  const classes = useMemo(() => classesOf(kinds), [kinds]);

  const search = useEventSearch(api, state, zone);
  useEffect(() => {
    for (const hit of search.items) note(hit.event.source, hit.event.kind);
  }, [search.items, note]);

  // New results: events that match, start inside the range and are not in the list yet. Whether
  // the person may see them is the server's decision; this match only decides what the banner says.
  // Each arrival keeps its source and kind, so that whether it is a detection is asked again with
  // the classes known when the banner is counted (a new vendor topic is classed a moment later).
  const [arrived, setArrived] = useState<{ key: string; events: ReadonlyMap<string, Arrival> }>({
    key: '',
    events: new Map(),
  });
  const searchKey = JSON.stringify(state);
  const latestState = useRef(state);
  useEffect(() => {
    latestState.current = state;
  });
  useEventStream(
    true,
    api.eventsSocketUrl(),
    (event: BoxEventModel) => {
      note(event.source, event.kind);
      if (!eventMatches(event, latestState.current, Date.now(), zone)) return;
      setArrived((last) => {
        const key = JSON.stringify(latestState.current);
        const events = new Map(last.key === key ? last.events : []);
        events.set(event.id, { source: event.source, kind: event.kind });
        return { key, events };
      });
    },
    () => undefined,
  );
  // Counted against the results now on the page (a reload that brought an event in takes it off
  // the banner), and only what the server would return: a detection by the classes known now.
  const newCount =
    arrived.key === searchKey
      ? [...arrived.events].filter(
          ([id, event]) =>
            countsAsNew(classes, event) && !search.items.some((hit) => hit.event.id === id),
        ).length
      : 0;
  const reloadFromTop = () => {
    setArrived({ key: '', events: new Map() });
    search.reload();
  };

  const [view, setView] = useState<ResultsView>('grid');
  const showGrid = wide && view === 'grid';
  const [open, setOpen] = useState(true);
  const [sheet, setSheet] = useState(false);
  const [choosingRange, setChoosingRange] = useState(false);
  const [opened, setOpened] = useState<EventHit | null>(null);

  const chips = [
    ...state.cameras.map((id) => ({
      id: `camera:${id}`,
      label: cameraName(id),
      remove: () => {
        setState({ ...state, cameras: state.cameras.filter((chosen) => chosen !== id) });
      },
    })),
    ...state.sources.map((source) => ({
      id: `source:${source}`,
      label: wholeSourceWords(source),
      remove: () => {
        setState({ ...state, sources: state.sources.filter((chosen) => chosen !== source) });
      },
    })),
    // A kind is never shown without its group ("Person · Camera"); the kinds one checkbox
    // stands for (two of the camera's services telling one picture problem) are one chip.
    ...typeChips(state.types, classes).map(([label, types]) => ({
      id: `type:${types.join(',')}`,
      label,
      remove: () => {
        setState({ ...state, types: state.types.filter((chosen) => !types.includes(chosen)) });
      },
    })),
  ];
  // Every event type cleared counts as a filter too: it is not the default.
  const activeCount = chips.length + (state.none === true ? 1 : 0);
  const clearFilters = () => {
    setState({ ...state, cameras: [], sources: [], types: [], none: false });
  };

  const filters = (inSheet: boolean) => (
    <SearchFilters
      cameras={devices}
      kinds={kinds}
      classes={classes}
      state={state}
      onChange={setState}
      sheet={inSheet}
      open={open}
      onOpenChange={setOpen}
      activeCount={activeCount}
      onClear={clearFilters}
    />
  );

  const customRange = typeof state.range === 'string' ? null : state.range;
  const rangeWords = customRange
    ? `${formatDateWords(customRange.from, { timeZone: zone, year: false })}, ${formatClock(customRange.from, { timeZone: zone })} to ${formatDateWords(customRange.to, { timeZone: zone, year: false })}, ${formatClock(customRange.to, { timeZone: zone })}`
    : null;

  return (
    <section aria-label="Search" className={styles.screen}>
      {desktop && filters(false)}
      <div className={styles.content}>
        <div className={styles.header}>
          <Select
            label="Time"
            hideLabel
            className={styles.timeSelect}
            options={RANGE_OPTIONS}
            value={typeof state.range === 'string' ? state.range : 'custom'}
            onChange={(event) => {
              if (event.target.value === 'custom') {
                setChoosingRange(true);
              } else {
                setState({ ...state, range: event.target.value as RangePreset });
              }
            }}
          />
          {!desktop && (
            <Button
              className={styles.filterButton}
              onClick={() => {
                setSheet(true);
              }}
            >
              <Icon icon={ListFilter} />
              Filters
              {activeCount > 0 && <span className={styles.filterCount}>{activeCount}</span>}
            </Button>
          )}
          {wide && (
            <SegmentedControl
              label="Show results as"
              className={styles.viewSwitch}
              options={[
                { value: 'grid', label: <Icon icon={LayoutGrid} />, ariaLabel: 'Grid' },
                { value: 'list', label: <Icon icon={List} />, ariaLabel: 'List' },
              ]}
              value={view}
              onChange={setView}
            />
          )}
        </div>
        {rangeWords !== null && (
          <p className={styles.rangeWords}>
            {rangeWords}{' '}
            <Button
              variant="link"
              className={styles.touch}
              onClick={() => {
                setChoosingRange(true);
              }}
            >
              Change
            </Button>
          </p>
        )}
        {chips.length > 0 && (
          <ul className={styles.chips} aria-label="Active filters">
            {chips.map((chip) => (
              <li key={chip.id}>
                <Chip label={chip.label} onRemove={chip.remove} />
              </li>
            ))}
          </ul>
        )}
        <EventResults
          search={search}
          noTypes={state.none === true}
          view={showGrid ? 'grid' : 'list'}
          zone={zone}
          now={now}
          cameraName={cameraName}
          onOpen={setOpened}
          tagOf={(hit) => kindTag(hit.event.source)}
          banner={
            newCount > 0 ? (
              <div className={styles.banner}>
                <Button variant="link" className={styles.touch} onClick={reloadFromTop}>
                  {newCount === 1 ? '1 new result' : `${String(newCount)} new results`} · Show
                </Button>
              </div>
            ) : undefined
          }
        />
      </div>
      {!desktop && sheet && (
        <BottomSheet
          title="Filters"
          onClose={() => {
            setSheet(false);
          }}
        >
          <div className={styles.sheetBody}>{filters(true)}</div>
          <Button
            variant="primary"
            block
            className={styles.touch}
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
      {opened !== null && (
        <QuickPlayer
          hit={opened}
          cameraName={cameraName(opened.event.cameraId)}
          tag={kindTag(opened.event.source)}
          frameRate={
            devices
              .find((device) => device.id === opened.event.cameraId)
              ?.streams.find((stream) => stream.role === 'sub')?.frameRate ?? null
          }
          previous={neighboursOf(search.items, opened.event.id).earlier}
          next={neighboursOf(search.items, opened.event.id).later}
          onGo={setOpened}
          onClose={() => {
            setOpened(null);
          }}
        />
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
            setState({ ...state, range });
          }}
        />
      )}
    </section>
  );
}
