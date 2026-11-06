import type { FeedChoice } from '../../feed/feedChoice';
import {
  conditionsOf,
  parseSearch,
  writeConditions,
  type EventSearchState,
} from '../search/searchAddress';

/*
 * The Events page's addresses (the events page plan, E-R1):
 * - `#/events?show=alerts`, `?show=detections`, `?show=all` or `?view=<id>`: a list as it is;
 * - the conditions after it (`range`, `camera`, `source`, `type`, as Search wrote them): a search;
 * - `#/events` alone: the list this user chose last on this browser;
 * - `#/events/rules`, `/rules/<id|new>`: the administrator's Rules tab and its editor.
 * A range the address does not name is any time, as a list is read.
 */

export const EVENTS_HREF = '#/events';
export const RULES_HREF = '#/events/rules';
export const ruleHref = (id: string) => `${RULES_HREF}/${encodeURIComponent(id)}`;

export type EventsTab = 'events' | 'rules';

export interface EventsAddress {
  tab: EventsTab;
  /** In Rules, the rule being edited (`new` for a new one). */
  editing: string | null;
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
    conditions.noCameras !== true
  );
}

function listOf(params: URLSearchParams): FeedChoice | null {
  const view = params.get('view');
  if (view !== null && view !== '') return `view:${view}`;
  const show = params.get('show');
  if (show === 'alerts' || show === 'detections' || show === 'all') return show;
  return null;
}

/** What the router hands the page (`rules/gate`, `?show=alerts&camera=gate`). */
export function parseEvents(path: string): EventsAddress {
  const queryAt = path.indexOf('?');
  const where = queryAt < 0 ? path : path.slice(0, queryAt);
  const params = new URLSearchParams(queryAt < 0 ? '' : path.slice(queryAt + 1));
  const [first = '', second] = where.split('/');
  const list = listOf(params);
  const conditions = conditionsOf(params, 'any');
  // The list is the page's, not a condition: a search keeps it beside its conditions.
  delete conditions.show;
  return {
    tab: first === 'rules' ? 'rules' : 'events',
    editing: first === 'rules' && second ? decodeURIComponent(second) : null,
    list,
    conditions,
  };
}

/** The address of a list and its conditions. */
export function eventsHref(list: FeedChoice, conditions: EventSearchState = LIST_AS_IS): string {
  const query = new URLSearchParams();
  if (list.startsWith('view:')) query.set('view', list.slice('view:'.length));
  else query.set('show', list);
  writeConditions(query, conditions, { anyUnwritten: true });
  return `${EVENTS_HREF}?${query.toString()}`;
}

/**
 * The Events page's address for an old one (E-R1), or null when `areaId` is not one of them. An
 * old bookmark, an open tab or a link lands on the same results:
 * - `#/search?…` is the same search: its list (`show`, All events when it named none) and its
 *   conditions, the last 24 hours when it named no range, as Search read it. Its Footage tab was
 *   never built, so `tab` and the footage's own parts go;
 * - `#/alerts` is the list chosen last, as the Alerts page opened; `#/alerts/rules…` is Rules, and
 *   a query is kept as it was.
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
