import type { FeedShow } from '../../api/types';
import type { ModuleSearch } from '../../modules/searchFilters';
import { ZoneClock } from '../zoneClock';
import { timeOfDayOf, type TimeOfDay } from './timeOfDay';

/*
 * A search lives in the address, so a bookmark keeps it (D11). Search's old address
 * (`#/search?tab=events&range=yesterday&camera=gate&source=onvif_profile_m&type=onvif_profile_t.motion`)
 * is read here and opens the Events page (`screens/events/eventsAddress.ts`). A preset stays a preset ("the
 * last 24 hours" is true when the address is opened); a custom range is two instants in
 * milliseconds. An address with a value this build cannot use falls back to the default of that
 * one part.
 */

export const RANGE_PRESETS = ['1h', '24h', 'today', 'yesterday', '7d', '30d'] as const;
export type RangePreset = (typeof RANGE_PRESETS)[number];

/** Any time (the Events page's lists, as the feed lists them), a preset, or a custom range. */
export type EventRange = 'any' | RangePreset | { from: number; to: number };

export interface EventSearchState {
  range: EventRange;
  cameras: string[];
  /** A whole source: every kind of it (`source=`). */
  sources: string[];
  /** One kind under its source, `<source>.<kind>` (`type=`). */
  types: string[];
  /**
   * Every event type was cleared (`type=none`): the search finds nothing until one is chosen. With
   * no source, no type and not this, the search is the default: Camera and Server, without the
   * camera's status reports (`isDefaultTypes`).
   */
  none?: boolean;
  /**
   * Every camera was cleared (an empty `camera=`): the search finds nothing until one is ticked
   * again. With no camera named and not this, every camera is searched (and ticked).
   */
  noCameras?: boolean;
  /** Alerts, Detections or All events; absent is All events. */
  show?: FeedShow;
  /** A saved filter's id: the events must pass it too. Not written in the address's conditions. */
  filter?: string;
  /** "Every day from 20:00 to 02:30" on the box's clock, over the range (`timeOfDayFrom`, `timeOfDayTo`); absent for any hour. */
  timeOfDay?: TimeOfDay;
  /**
   * A module's search filters (1f Task 18, `modules/searchFilters.tsx`): a read's text (`text=`,
   * `?` one character, `*` any run) and the lists a read is on (`list=`). Kept in the address while
   * no module that asks them is on, and asked only while one is.
   */
  text?: string;
  /** With a `text`: also the reads one character off a part of it (`near=1`), asked for. */
  near?: boolean;
  lists?: string[];
  /** The faces module's people by id (`person=`): a face that named any of them (1h Task 13). */
  people?: string[];
  /** A face that named no one (`unknownFaces=1`); with `people`, either. */
  unknownFaces?: boolean;
  /**
   * A sentence of what to find (1g Task 13, `describe=`), ranked by a module's results, and the
   * phrases of it the user kept in it rather than as chips (`keep=`). Kept in the address like the
   * others, asked only while a module that ranks it is on.
   */
  describe?: string;
  keep?: string[];
  /**
   * An object to find others like (`similar=`), ranked by a module's results in place of a
   * sentence: an address with both is this search. Kept and asked like the sentence.
   */
  similar?: string;
  /** With `similar`: also objects of other labels than its own (`anyLabel=1`). */
  anyLabel?: boolean;
}

/** The modules' part of a search: none asks nothing. */
export const asksModules = (
  state: Pick<
    EventSearchState,
    'text' | 'lists' | 'people' | 'unknownFaces' | 'describe' | 'similar'
  >,
) =>
  (state.text ?? '') !== '' ||
  (state.lists ?? []).length > 0 ||
  (state.people ?? []).length > 0 ||
  state.unknownFaces === true ||
  (state.describe ?? '') !== '' ||
  (state.similar ?? '') !== '';

/** A search without the modules' part. */
export function withoutModules(state: EventSearchState): EventSearchState {
  const rest = { ...state };
  delete rest.text;
  delete rest.near;
  delete rest.lists;
  delete rest.people;
  delete rest.unknownFaces;
  delete rest.describe;
  delete rest.keep;
  delete rest.similar;
  delete rest.anyLabel;
  return rest;
}

/** The search with only those fields of the modules' part that a module that is on asks. */
export function withModuleFields(
  state: EventSearchState,
  fields: ReadonlySet<keyof ModuleSearch>,
): EventSearchState {
  const asked = moduleSearchOf(state);
  const kept: ModuleSearch = Object.fromEntries(
    Object.entries(asked).filter(([field]) => fields.has(field as keyof ModuleSearch)),
  );
  return withModuleSearch(state, kept);
}

/** The modules' part of a search, as their filters and ranked results take it. */
export function moduleSearchOf(state: EventSearchState): ModuleSearch {
  return {
    ...(state.text === undefined ? {} : { text: state.text }),
    ...(state.near === true ? { near: true } : {}),
    ...(state.lists === undefined ? {} : { lists: state.lists }),
    ...(state.people === undefined ? {} : { people: state.people }),
    ...(state.unknownFaces === true ? { unknownFaces: true } : {}),
    ...(state.describe === undefined ? {} : { describe: state.describe }),
    ...(state.keep === undefined ? {} : { keep: state.keep }),
    ...(state.similar === undefined ? {} : { similar: state.similar }),
    ...(state.anyLabel === true ? { anyLabel: true } : {}),
  };
}

/** The search with the modules' part as they changed it: what asks nothing is left out. */
export function withModuleSearch(state: EventSearchState, next: ModuleSearch): EventSearchState {
  const describe = next.describe ?? '';
  return {
    ...withoutModules(state),
    ...(next.text === undefined || next.text === '' ? {} : { text: next.text }),
    ...(next.near === true && next.text !== undefined && next.text !== '' ? { near: true } : {}),
    ...(next.lists === undefined || next.lists.length === 0 ? {} : { lists: [...next.lists] }),
    ...(next.people === undefined || next.people.length === 0 ? {} : { people: [...next.people] }),
    ...(next.unknownFaces === true ? { unknownFaces: true } : {}),
    ...(describe === '' ? {} : { describe }),
    ...(describe === '' || next.keep === undefined || next.keep.length === 0
      ? {}
      : { keep: [...next.keep] }),
    ...(next.similar === undefined || next.similar === '' ? {} : { similar: next.similar }),
    ...(next.anyLabel === true && next.similar !== undefined && next.similar !== ''
      ? { anyLabel: true }
      : {}),
  };
}

/** Nothing can match: every event type or every camera was cleared. */
export const searchesNothing = (state: Pick<EventSearchState, 'none' | 'noCameras'>) =>
  state.none === true || state.noCameras === true;

/** No event type was chosen: the default, Camera and Server without the camera's status reports. */
export const isDefaultTypes = (state: Pick<EventSearchState, 'sources' | 'types' | 'none'>) =>
  state.none !== true && state.sources.length === 0 && state.types.length === 0;

/** The footage search's state; Task 8 fills the screen that uses it. */
export interface FootageSearchState {
  mode: 'moment' | 'days';
  at?: number;
  from?: string;
  to?: string;
  cameras: string[];
}

export type SearchTab = 'events' | 'footage';

export interface SearchAddress {
  tab: SearchTab;
  events: EventSearchState;
  footage: FootageSearchState;
}

export const DEFAULT_RANGE: RangePreset = '24h';

const HOUR_MS = 3_600_000;
const DAY_MS = 24 * HOUR_MS;
const DAY = /^\d{4}-\d{2}-\d{2}$/;
const MILLISECONDS = /^\d{1,15}$/;
/** The longest object id the box takes. */
const OBJECT_ID_MAX = 64;

const isPreset = (value: string | null): value is RangePreset =>
  value !== null && (RANGE_PRESETS as readonly string[]).includes(value);

const unique = (values: string[]) => [...new Set(values.filter((value) => value !== ''))];

/** `<source>.<kind>`: the first dot splits it, and neither side may be empty. */
const isType = (value: string) => value.indexOf('.') > 0 && value.indexOf('.') < value.length - 1;

function milliseconds(value: string | null): number | null {
  if (value === null || !MILLISECONDS.test(value)) return null;
  const ms = Number(value);
  return Number.isSafeInteger(ms) ? ms : null;
}

function rangeOfQuery(
  query: URLSearchParams,
  fallback: EventRange = DEFAULT_RANGE,
): EventSearchState['range'] {
  const written = query.get('range');
  if (isPreset(written)) return written;
  if (written === 'any') return 'any';
  const from = milliseconds(query.get('from'));
  const to = milliseconds(query.get('to'));
  if (written === 'custom' && from !== null && to !== null && to > from) return { from, to };
  return fallback;
}

/**
 * The conditions of a query (`range`, `camera`, `source`, `type`, `show`); a range the query does
 * not name is `fallback`: Search's last 24 hours, or any time on the Events page.
 */
export function conditionsOf(
  params: URLSearchParams,
  fallback: EventRange = DEFAULT_RANGE,
): EventSearchState {
  const cameras = unique(params.getAll('camera'));
  const events: EventSearchState = {
    range: rangeOfQuery(params, fallback),
    cameras,
    sources: unique(params.getAll('source')),
    types: unique(params.getAll('type').filter(isType)),
  };
  if (params.getAll('type').includes('none') && events.sources.length + events.types.length === 0) {
    events.none = true;
  }
  // An empty `camera=` is every camera cleared; it cannot be a camera's id.
  if (params.has('camera') && cameras.length === 0) events.noCameras = true;
  const show = params.get('show');
  if (show === 'alerts' || show === 'detections') events.show = show;
  const timeOfDay = timeOfDayOf(params.get('timeOfDayFrom'), params.get('timeOfDayTo'));
  if (timeOfDay !== null) events.timeOfDay = timeOfDay;
  const text = params.get('text')?.trim() ?? '';
  if (text !== '') events.text = text;
  if (text !== '' && params.get('near') === '1') events.near = true;
  const lists = unique(params.getAll('list'));
  if (lists.length > 0) events.lists = lists;
  const people = unique(params.getAll('person'));
  if (people.length > 0) events.people = people;
  if (params.get('unknownFaces') === '1') events.unknownFaces = true;
  const similar = params.get('similar')?.trim() ?? '';
  if (similar !== '' && similar.length <= OBJECT_ID_MAX) {
    events.similar = similar;
    if (params.get('anyLabel') === '1') events.anyLabel = true;
  }
  const describe = events.similar === undefined ? (params.get('describe')?.trim() ?? '') : '';
  if (describe !== '') {
    events.describe = describe;
    const keep = unique(params.getAll('keep'));
    if (keep.length > 0) events.keep = keep;
  }
  return events;
}

/** What followed `#/search?` (a leading `?` is allowed: it is what the router hands a screen). */
export function parseSearch(query: string): SearchAddress {
  const params = new URLSearchParams(query.startsWith('?') ? query.slice(1) : query);
  const events = conditionsOf(params);
  const cameras = events.cameras;
  const mode = params.get('mode') === 'days' ? 'days' : 'moment';
  const at = milliseconds(params.get('at'));
  const from = params.get('from');
  const to = params.get('to');
  const footage: FootageSearchState = {
    mode,
    ...(at === null ? {} : { at }),
    ...(from !== null && DAY.test(from) ? { from } : {}),
    ...(to !== null && DAY.test(to) ? { to } : {}),
    cameras,
  };
  return { tab: params.get('tab') === 'footage' ? 'footage' : 'events', events, footage };
}

/**
 * Writes a search's conditions into `query`: the range (`any` left out when `anyUnwritten`, the
 * Events page's default), the cameras, sources and kinds. `show` is the caller's.
 */
export function writeConditions(
  query: URLSearchParams,
  events: EventSearchState,
  { anyUnwritten = false }: { anyUnwritten?: boolean } = {},
): void {
  if (typeof events.range === 'string') {
    if (!(anyUnwritten && events.range === 'any')) query.set('range', events.range);
  } else {
    query.set('range', 'custom');
    query.set('from', String(events.range.from));
    query.set('to', String(events.range.to));
  }
  if (events.timeOfDay !== undefined) {
    query.set('timeOfDayFrom', events.timeOfDay.from);
    query.set('timeOfDayTo', events.timeOfDay.to);
  }
  for (const camera of events.cameras) query.append('camera', camera);
  if (events.noCameras === true && events.cameras.length === 0) query.append('camera', '');
  for (const source of events.sources) query.append('source', source);
  for (const type of events.types) query.append('type', type);
  if (events.none === true) query.append('type', 'none');
  if (events.text !== undefined && events.text !== '') {
    query.set('text', events.text);
    if (events.near === true) query.set('near', '1');
  }
  for (const list of events.lists ?? []) query.append('list', list);
  for (const person of events.people ?? []) query.append('person', person);
  if (events.unknownFaces === true) query.set('unknownFaces', '1');
  if (events.describe !== undefined && events.describe !== '') {
    query.set('describe', events.describe);
    for (const phrase of events.keep ?? []) query.append('keep', phrase);
  }
  if (events.similar !== undefined && events.similar !== '') {
    query.set('similar', events.similar);
    if (events.anyLabel === true) query.set('anyLabel', '1');
  }
}

/** The instants a preset means now, in `zone`: today and yesterday are days of the box. */
export function rangeOf(
  range: EventSearchState['range'],
  now: number,
  zone: string,
): { from: number; to: number } {
  if (typeof range !== 'string') return range;
  switch (range) {
    case 'any':
      return { from: 0, to: now };
    case '1h':
      return { from: now - HOUR_MS, to: now };
    case '24h':
      return { from: now - DAY_MS, to: now };
    case '7d':
      return { from: now - 7 * DAY_MS, to: now };
    case '30d':
      return { from: now - 30 * DAY_MS, to: now };
    case 'today': {
      const day = new ZoneClock(zone).day(now);
      return { from: day.fromMs, to: day.toMs };
    }
    case 'yesterday': {
      const clock = new ZoneClock(zone);
      const today = clock.day(now);
      const day = clock.day(today.fromMs - 1);
      return { from: day.fromMs, to: day.toMs };
    }
  }
}
