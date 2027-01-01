import { currentChoice, filterIdOf, type FeedChoice } from '../../feed/feedChoice';
import {
  asksModules,
  conditionsOf,
  parseSearch,
  writeConditions,
  type EventSearchState,
} from '../search/searchAddress';

/*
 * The Events page's addresses:
 * - `#/events?show=detections`, `?show=all` or `?filter=<id>`: a list as it is;
 * - the conditions after it (`range`, `camera`, `source`, `type`, as Search wrote them): a search;
 * - `#/events` alone: the list this user chose last on this browser;
 * - `?event=<id>`: a notice's link, that event playing over the list (`eventHref`).
 * `#/events/notifications` is the Notifications tab, `?filter=<id>` with that row's panel open. Older addresses still land: `?view=<id>` is that view's filter (same id), `?show=alerts` is
 * Detections, and the old Rules tab's `#/events/rules/<id>` is the rule's filter (same id).
 * A range the address does not name is any time, as a list is read.
 */

export const EVENTS_HREF = '#/events';
/** The Notifications tab: every filter that notifies me, and the notices sent. */
export const NOTIFICATIONS_HREF = '#/events/notifications';

/** The Notifications tab with one filter's panel open (a camera's Notifications tab links here). */
export const notificationHref = (filterId: string) =>
  `${NOTIFICATIONS_HREF}?${new URLSearchParams({ filter: filterId }).toString()}`;

/** The filter whose panel `notifications?filter=<id>` opens; null for none. */
export function notificationFilterOf(path: string): string | null {
  const queryAt = path.indexOf('?');
  if (queryAt < 0 || path.slice(0, queryAt) !== 'notifications') return null;
  const id = new URLSearchParams(path.slice(queryAt + 1)).get('filter');
  return id === null || id === '' ? null : id;
}

/**
 * One event's preview (a notice's link, `NoticeTexts.EventPath` on the box): the Events page with
 * that event playing, whether or not the list shown holds it.
 */
export const eventHref = (eventId: string) =>
  `${EVENTS_HREF}?${new URLSearchParams({ event: eventId }).toString()}`;

/** The event whose preview `?event=<id>` opens; null for none. */
export function linkedEventOf(path: string): string | null {
  const queryAt = path.indexOf('?');
  if (queryAt < 0 || path.slice(0, queryAt) !== '') return null;
  const id = new URLSearchParams(path.slice(queryAt + 1)).get('event');
  return id === null || id === '' ? null : id;
}

/** A new filter to open, one camera and one of its zones already chosen (`zoneFilterHref`). */
export interface ZoneFilterDraft {
  cameraId: string;
  zoneId: string;
  /** The zone's name: the new filter's, until it is renamed. */
  name: string;
}

/**
 * "Make a filter for this zone": the Events page with a new filter's editor open,
 * the camera and the zone (by its id) already chosen. Not a search: the filter is on the box only
 * once saved, and the address goes back to the list's own at once.
 */
export const zoneFilterHref = ({ cameraId, zoneId, name }: ZoneFilterDraft) =>
  `${EVENTS_HREF}?${new URLSearchParams({ newFilterCamera: cameraId, newFilterZone: zoneId, newFilterName: name }).toString()}`;

/** The new filter `zoneFilterHref` asks for; null for none. */
export function zoneFilterOf(path: string): ZoneFilterDraft | null {
  const queryAt = path.indexOf('?');
  if (queryAt < 0 || path.slice(0, queryAt) !== '') return null;
  const params = new URLSearchParams(path.slice(queryAt + 1));
  const cameraId = params.get('newFilterCamera') ?? '';
  const zoneId = params.get('newFilterZone') ?? '';
  if (cameraId === '' || zoneId === '') return null;
  return { cameraId, zoneId, name: params.get('newFilterName') ?? '' };
}

/** A new filter to open for a person or a thing known by name (`namedFilterHref`). */
export interface NamedFilterDraft {
  id: string;
  /** Its name: the new filter's, until it is renamed. */
  name: string;
}

/**
 * "New filter" on a vehicle's card or a person's page: the Events page with a new filter's editor
 * open, the thing ticked in By name. Like a zone's (`zoneFilterHref`), it is a filter only once
 * saved, and the address goes back to the list's own at once.
 */
export const namedFilterHref = ({ id, name }: NamedFilterDraft) =>
  `${EVENTS_HREF}?${new URLSearchParams({ newFilterFor: id, newFilterName: name }).toString()}`;

/** The new filter `namedFilterHref` asks for; null for none. */
export function namedFilterOf(path: string): NamedFilterDraft | null {
  const queryAt = path.indexOf('?');
  if (queryAt < 0 || path.slice(0, queryAt) !== '') return null;
  const params = new URLSearchParams(path.slice(queryAt + 1));
  const id = params.get('newFilterFor') ?? '';
  return id === '' ? null : { id, name: params.get('newFilterName') ?? '' };
}

/**
 * "New filter" from a page that is about being told (the empty Notifications tab): the Events page
 * with a new filter's editor open, as its own New filter opens it, and Notify me on.
 */
export const NEW_FILTER_HREF = `${EVENTS_HREF}?newFilter=notify`;

/** Whether an address asks for a new filter with Notify me on (`NEW_FILTER_HREF`). */
export function asksNewFilter(path: string): boolean {
  const queryAt = path.indexOf('?');
  if (queryAt < 0 || path.slice(0, queryAt) !== '') return false;
  return new URLSearchParams(path.slice(queryAt + 1)).get('newFilter') === 'notify';
}

export interface EventsAddress {
  /** The list the address names; null for the one chosen last. */
  list: FeedChoice | null;
  /** The conditions; any time and nothing chosen is the list as it is. */
  conditions: EventSearchState;
}

/** The conditions of a list as it is: any time, every camera and every kind. */
export const LIST_AS_IS: EventSearchState = { range: 'any', cameras: [], sources: [], types: [] };

/** True when no condition is set: the list is shown as it is (the feed), not searched. */
export function isListAsIs(conditions: EventSearchState): boolean {
  return (
    conditions.range === 'any' &&
    conditions.cameras.length === 0 &&
    conditions.sources.length === 0 &&
    conditions.types.length === 0 &&
    conditions.none !== true &&
    conditions.noCameras !== true &&
    conditions.timeOfDay === undefined &&
    !asksModules(conditions)
  );
}

function listOf(params: URLSearchParams): FeedChoice | null {
  for (const name of ['filter', 'view']) {
    const id = params.get(name);
    if (id !== null && id !== '') return `filter:${id}`;
  }
  const show = params.get('show');
  if (show === 'alerts' || show === 'detections' || show === 'all') return currentChoice(show);
  return null;
}

/** What the router hands the page (`?show=detections&camera=gate`, `?filter=f1`, an old `rules/<id>`). */
export function parseEvents(path: string): EventsAddress {
  const queryAt = path.indexOf('?');
  const where = queryAt < 0 ? path : path.slice(0, queryAt);
  const params = new URLSearchParams(queryAt < 0 ? '' : path.slice(queryAt + 1));
  const [first = '', second] = where.split('/');
  // The old Rules tab: a rule is its filter now; the tab itself and a new rule are the list chosen last.
  const rule =
    first === 'rules' && second !== undefined && second !== '' && second !== 'new'
      ? decodeURIComponent(second)
      : null;
  const list: FeedChoice | null = rule !== null ? `filter:${rule}` : listOf(params);
  const conditions = conditionsOf(params, 'any');
  // The list is the page's, not a condition: a search keeps it beside its conditions.
  delete conditions.show;
  return { list, conditions };
}

/** The address of a list and its conditions. */
export function eventsHref(list: FeedChoice, conditions: EventSearchState = LIST_AS_IS): string {
  const query = new URLSearchParams();
  const current = currentChoice(list);
  const filterId = filterIdOf(current);
  if (filterId !== null) query.set('filter', filterId);
  else query.set('show', current);
  writeConditions(query, conditions, { anyUnwritten: true });
  return `${EVENTS_HREF}?${query.toString()}`;
}

/** A saved filter on the Events page: its results and its editor. */
export const filterHref = (filterId: string) => eventsHref(`filter:${filterId}`);

/** The same with its editor open: where a page that shows what the filter is for leads to it. */
export const filterEditHref = (filterId: string) => `${filterHref(filterId)}&edit=1`;

/** Whether the address asks for its filter's editor (`filterEditHref`): once, then it is the list's own. */
export function editsFilter(path: string): boolean {
  const queryAt = path.indexOf('?');
  if (queryAt < 0 || path.slice(0, queryAt) !== '') return false;
  const params = new URLSearchParams(path.slice(queryAt + 1));
  return params.get('edit') === '1' && (params.get('filter') ?? '') !== '';
}

/**
 * The Detections search of one camera's people: where "Make a filter for this camera" goes from the camera's
 * Autotrack card, its camera and Person already chosen, for Save as filter.
 */
export const cameraPeopleHref = (cameraId: string) =>
  eventsHref('detections', {
    ...LIST_AS_IS,
    cameras: [cameraId],
    types: ['server_analytics.person'],
  });

/**
 * The Events page's address for an old one, or null when `areaId` is not one of them. An
 * old bookmark, an open tab or a link lands on the same results:
 * - `#/search?…` is the same search: its list (`show`, All events when it named none) and its
 *   conditions, the last 24 hours when it named no range, as Search read it. Its Footage tab was
 *   never built, so `tab` and the footage's own parts go;
 * - `#/alerts` is the list chosen last, as the Alerts page opened; `#/alerts/rules…` the old Rules
 *   tab's address (a rule's filter), and a query is kept as it was.
 */
export function legacyEventsHref(areaId: string, path: string): string | null {
  if (areaId === 'search') {
    const queryAt = path.indexOf('?');
    const { events } = parseSearch(queryAt < 0 ? '' : path.slice(queryAt));
    const { show, ...conditions } = events;
    return eventsHref(show ?? 'all', conditions);
  }
  if (areaId === 'alerts') {
    const rest = path === '' ? '' : path.startsWith('?') ? path : `/${path}`;
    return `${EVENTS_HREF}${rest}`;
  }
  return null;
}
