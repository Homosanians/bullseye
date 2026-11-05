import type { FeedShow } from '../../api/types';
import { ZoneClock } from '../zoneClock';

/*
 * A search lives in the address, so a bookmark keeps it (D11): `#/search?tab=events&range=yesterday
 * &camera=gate&source=onvif_profile_m&type=onvif_profile_t.motion`. A preset stays a preset ("the
 * last 24 hours" is true when the address is opened); a custom range is two instants in
 * milliseconds. An address with a value this build cannot use falls back to the default of that
 * one part.
 */

export const RANGE_PRESETS = ['1h', '24h', 'today', 'yesterday', '7d', '30d'] as const;
export type RangePreset = (typeof RANGE_PRESETS)[number];

export interface EventSearchState {
  range: RangePreset | { from: number; to: number };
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

function rangeOfQuery(query: URLSearchParams): EventSearchState['range'] {
  const written = query.get('range');
  if (isPreset(written)) return written;
  const from = milliseconds(query.get('from'));
  const to = milliseconds(query.get('to'));
  if (written === 'custom' && from !== null && to !== null && to > from) return { from, to };
  return DEFAULT_RANGE;
}

/** What follows `#/search?` (a leading `?` is allowed: it is what the router hands a screen). */
export function parseSearch(query: string): SearchAddress {
  const params = new URLSearchParams(query.startsWith('?') ? query.slice(1) : query);
  const cameras = unique(params.getAll('camera'));
  const events: EventSearchState = {
    range: rangeOfQuery(params),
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

/** The hash of a search; the parts of a tab that is not shown are left out. */
export function searchHref(state: {
  tab: SearchTab;
  events?: EventSearchState;
  footage?: FootageSearchState;
}): string {
  const query = new URLSearchParams();
  query.set('tab', state.tab);
  if (state.tab === 'events') {
    const events = state.events;
    if (events) {
      if (typeof events.range === 'string') {
        query.set('range', events.range);
      } else {
        query.set('range', 'custom');
        query.set('from', String(events.range.from));
        query.set('to', String(events.range.to));
      }
      for (const camera of events.cameras) query.append('camera', camera);
      if (events.noCameras === true && events.cameras.length === 0) query.append('camera', '');
      for (const source of events.sources) query.append('source', source);
      for (const type of events.types) query.append('type', type);
      if (events.none === true) query.append('type', 'none');
      if (events.show !== undefined && events.show !== 'all') query.set('show', events.show);
    }
  } else {
    const footage = state.footage;
    if (footage) {
      query.set('mode', footage.mode);
      if (footage.at !== undefined) query.set('at', String(Math.round(footage.at)));
      if (footage.from !== undefined) query.set('from', footage.from);
      if (footage.to !== undefined) query.set('to', footage.to);
      for (const camera of footage.cameras) query.append('camera', camera);
    }
  }
  return `#/search?${query.toString()}`;
}

/** The instants a preset means now, in `zone`: today and yesterday are days of the box. */
export function rangeOf(
  range: EventSearchState['range'],
  now: number,
  zone: string,
): { from: number; to: number } {
  if (typeof range !== 'string') return range;
  switch (range) {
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
