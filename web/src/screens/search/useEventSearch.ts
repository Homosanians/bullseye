import { useCallback, useEffect, useRef, useState } from 'react';
import {
  FEED_MAX_LIMIT,
  type BoxEventModel,
  type EventClass,
  type EventHit,
  type EventSearchQuery,
  type EventSearchResponse,
  type FeedFilter,
  type FeedRow,
  type RulePick,
} from '../../api/types';
import type { EventReader } from '../../events/liveEvents';
import { rowEvent, scopedFilter } from '../../feed/feedRows';
import type { RankedQuery } from '../../modules/searchFilters';
import { isCameraStatus } from '../../events/eventWords';
import { rangeOf, searchesNothing, type EventSearchState } from './searchAddress';
import { anchoredRange, overlapsTimeOfDay } from './timeOfDay';

/**
 * The feed's filter for a search's conditions, over `base` (a view's own filter, or
 * none): the cameras chosen, the sources and the kinds (a `type=`'s kind) each replace the base's
 * "Only these" of their list, and its "Leave out" lists, zones and labels stay. What a search asks
 * the feed and what "Save as view" keeps are this one filter.
 */
export function conditionsFilter(
  base: FeedFilter,
  conditions: Pick<EventSearchState, 'cameras' | 'sources' | 'types'>,
): FeedFilter {
  const kinds = conditions.types.map((type) => type.slice(type.indexOf('.') + 1));
  const only = (list: readonly string[], was: RulePick | undefined): RulePick => ({
    include: [...list],
    leaveOut: was?.leaveOut ?? [],
  });
  const filter: FeedFilter = { ...base };
  if (conditions.sources.length > 0) filter.sources = only(conditions.sources, base.sources);
  if (kinds.length > 0) filter.kinds = only([...new Set(kinds)], base.kinds);
  if (conditions.cameras.length > 0) filter.cameras = only(conditions.cameras, base.cameras);
  return filter;
}

/**
 * A feed row as a result: its rule and label are its details, and the row is kept for its actions.
 * The feed says nothing of the footage: a user who may not play recordings (`mayPlay` false) gets
 * it as not allowed, so no player is built for them and the way to live is offered instead.
 */
export function hitOfRow(row: FeedRow, mayPlay = true): EventHit {
  return {
    event: { ...rowEvent(row), id: row.id },
    details: {
      rule: row.ruleName ?? null,
      objectClass: row.label,
      confidence: row.score,
      timeSource: null,
      ...(row.foundLater === true ? { foundLater: true } : {}),
      ...(row.ptzAway === true ? { ptzAway: true } : {}),
    },
    footage: mayPlay ? 'available' : 'not-allowed',
    ...(row.urgency === 'critical' ? { urgency: 'critical' as const } : {}),
    // The camera's own rolls, as a search result has them; an older box sends none (the built-in ones).
    ...(row.preRollMs === undefined ? {} : { preRollMs: row.preRollMs }),
    ...(row.postRollMs === undefined ? {} : { postRollMs: row.postRollMs }),
    feedRow: row,
  };
}

/**
 * One page of the search: every event (`GET search/events`), or the Alerts or the Detections
 * from the feed, as results. The feed pages by its own cursor, and counts no total.
 */
export async function searchPage(
  reader: EventReader,
  state: Pick<EventSearchState, 'show'>,
  query: EventSearchQuery,
  /** The user may play recordings: a feed row's footage is theirs (`hitOfRow`). */
  mayPlay = true,
): Promise<EventSearchResponse> {
  const show = state.show ?? 'all';
  // A module's read text or lists ask for its read events, which only the search route holds.
  if (
    show === 'all' ||
    query.text !== undefined ||
    (query.lists ?? []).length > 0 ||
    (query.people ?? []).length > 0 ||
    query.unknownFaces === true
  ) {
    return reader.search(query);
  }
  const chosen = conditionsFilter(query.filter === undefined ? {} : { saved: query.filter }, {
    cameras: [],
    sources: query.sources ?? [],
    types: query.types ?? [],
  });
  // The cameras chosen, or above the feed's scope (64) no list: every camera, as the feed does.
  const filter: FeedFilter =
    query.cameras && query.cameras.length > 0 ? scopedFilter(chosen, query.cameras) : chosen;
  const page = await reader.feed(show, filter, {
    ...(query.from ? { from: query.from } : {}),
    ...(query.to ? { to: query.to } : {}),
    ...(query.before ? { before: query.before } : {}),
    ...(query.timeOfDayFrom && query.timeOfDayTo
      ? { timeOfDayFrom: query.timeOfDayFrom, timeOfDayTo: query.timeOfDayTo }
      : {}),
    limit: Math.min(query.limit ?? PAGE_SIZE, FEED_MAX_LIMIT),
  });
  return {
    items: page.items.map((row) => hitOfRow(row, mayPlay)),
    ...(page.next ? { next: page.next } : {}),
  };
}

/** The range of a search as the server is asked it: no start for any time. */
function askedRange(state: EventSearchState, now: number, zone: string) {
  const asIs = rangeOf(state.range, now, zone);
  // Days with hours are the evenings of those days into the next mornings (`anchoredRange`).
  const { from, to } =
    typeof state.range !== 'string' && state.timeOfDay !== undefined
      ? anchoredRange(asIs, state.timeOfDay, zone)
      : asIs;
  return {
    from: state.range === 'any' ? '' : new Date(from).toISOString(),
    to: new Date(to).toISOString(),
  };
}

/**
 * The search's other words as a module's ranked results ask them (1g Task 13): the range (no `from`
 * for any time), the cameras, the kinds (a whole source as no kind: the ranked route takes kinds)
 * and the saved filter.
 */
export function rankedQueryOf(state: EventSearchState, now: number, zone: string): RankedQuery {
  const { from, to } = askedRange(state, now, zone);
  return {
    ...(from === '' ? {} : { from }),
    to,
    cameras: state.cameras,
    types: state.types,
    ...(state.filter === undefined ? {} : { filter: state.filter }),
  };
}

/** The query of one page: the range (no `from` for any time), the cameras, sources and kinds. */
function queryOf(state: EventSearchState, from: string, to: string): EventSearchQuery {
  return {
    ...(from === '' ? {} : { from }),
    to,
    cameras: state.cameras,
    sources: state.sources,
    types: state.types,
    ...(state.filter === undefined ? {} : { filter: state.filter }),
    ...(state.timeOfDay === undefined
      ? {}
      : { timeOfDayFrom: state.timeOfDay.from, timeOfDayTo: state.timeOfDay.to }),
    ...(state.text === undefined || state.text === '' ? {} : { text: state.text }),
    ...(state.near === true && (state.text ?? '') !== '' ? { near: true } : {}),
    ...((state.lists ?? []).length === 0 ? {} : { lists: [...(state.lists ?? [])] }),
    ...((state.people ?? []).length === 0 ? {} : { people: [...(state.people ?? [])] }),
    ...(state.unknownFaces === true ? { unknownFaces: true } : {}),
    limit: PAGE_SIZE,
  };
}

/** One page of the search; the server allows 200 at most. Load more asks the next one by its cursor, with no cap on how many are kept. */
export const PAGE_SIZE = 50;

export interface SearchTotal {
  count: number;
  /** There are more than `count` (the server counts up to its cap). */
  more: boolean;
}

interface Held {
  key: string;
  /** The search these results answer. */
  state: EventSearchState;
  items: EventHit[];
  next: string | null;
  total: SearchTotal | null;
  /** The range, fixed when the first page was asked, so that the pages that follow ask the same; no start (empty) for any time. */
  from: string;
  to: string;
  failed: unknown;
  /** The results a refresh of the top brought in after the first page (they show their arrival). */
  fresh: ReadonlySet<string>;
  /** The refreshes of the top asked before these results were (`useEventSearch`'s count of them). */
  upTo: number;
}

const NONE_FRESH: ReadonlySet<string> = new Set();

const startOf = (hit: EventHit) => Date.parse(hit.event.start);

export interface EventSearch {
  /** `loading`: nothing to show yet (the first load). `ready` with `stale`: a new search is loading and the results are the last one's. */
  status: 'loading' | 'ready' | 'failed';
  stale: boolean;
  items: readonly EventHit[];
  total: SearchTotal | null;
  /** More pages exist and can be loaded. */
  hasMore: boolean;
  error: unknown;
  loadingMore: boolean;
  moreError: unknown;
  more: () => void;
  /** Asks again from the top. */
  reload: () => void;
  /**
   * Asks the server for the newest page again and puts what it did not hold yet in its place,
   * keeping the pages already loaded: new results come in without a reload. Calls while one is
   * on the way make one more ask after it.
   */
  refreshTop: () => void;
  /** The ids of the results a `refreshTop` brought in, which show their arrival. */
  fresh: ReadonlySet<string>;
}

/**
 * The newest page merged into the results held: what is new goes in by its start (newest first),
 * the count is the server's new one, and the pages loaded below stay with their cursor. A full page that is all new
 * leaves a gap of unknown results under it, so it starts the list over instead.
 */
export function mergeTop(
  held: Pick<Held, 'items' | 'next' | 'total' | 'fresh'>,
  page: { items: readonly EventHit[]; next?: string; total?: SearchTotal },
): Pick<Held, 'items' | 'next' | 'total' | 'fresh'> {
  const seen = new Set(held.items.map((hit) => hit.event.id));
  const added = page.items.filter((hit) => !seen.has(hit.event.id));
  const total = page.total ?? held.total;
  if (added.length === 0) return { ...held, total };
  const fresh = new Set([...held.fresh, ...added.map((hit) => hit.event.id)]);
  if (page.next !== undefined && added.length === page.items.length) {
    return { items: [...page.items], next: page.next, total, fresh };
  }
  // A stable sort: results with the same start keep the server's order, the new ones first.
  const merged = [...added, ...held.items].sort((a, b) => startOf(b) - startOf(a));
  return { ...held, items: merged, total, fresh };
}

/**
 * Whether a new event is a result the search would return, so that the newest page is asked
 * again: a detection by the classes known now (the server's own events never; a camera kind by
 * the server's class, or, before the server has classed it, by the fallback: a camera's own
 * vendor topic is status until the server says otherwise). Asked again when the classes change,
 * so that an alarm counts once its class arrives.
 */
export function countsAsNew(
  classes: ReadonlyMap<string, EventClass>,
  event: Pick<BoxEventModel, 'source' | 'kind'>,
): boolean {
  return event.source !== 'system' && !isCameraStatus(classes, event.source, event.kind);
}

/**
 * Whether an event, as the events socket brings it, matches the search: the camera, then the
 * source or the kind (a union, as the server's), and its start inside the range. The server's own
 * events never do. Whether a camera kind is a detection is `countsAsNew`. It only decides when to
 * ask the server for the newest page again: what the person may see is the server's decision, and
 * only what the server answers is shown.
 */
export function eventMatches(
  event: BoxEventModel,
  state: EventSearchState,
  now: number,
  zone: string,
): boolean {
  if (searchesNothing(state)) return false;
  if (event.source === 'system') return false;
  if (
    state.cameras.length > 0 &&
    !(event.cameraId !== null && state.cameras.includes(event.cameraId))
  ) {
    return false;
  }
  if (
    state.sources.length + state.types.length > 0 &&
    !state.sources.includes(event.source) &&
    !state.types.includes(`${event.source}.${event.kind}`)
  ) {
    return false;
  }
  const start = Date.parse(event.start);
  const { from, to } = rangeOf(state.range, now, zone);
  if (start < from) return false;
  // Every day from 20:00 to 02:30: a new event is going on now, so it ends now at the latest.
  const end = event.end === null ? now : Date.parse(event.end);
  if (state.timeOfDay !== undefined && !overlapsTimeOfDay(start, end, state.timeOfDay, zone)) {
    return false;
  }
  // A relative range ends now, and an event is new: only a fixed end (a custom range, yesterday) bounds it.
  const fixedEnd = typeof state.range !== 'string' || state.range === 'yesterday';
  return !fixedEnd || start < to;
}

/** The search of events, paged by cursor. Changing the state or asking again starts from the top. */
export function useEventSearch(
  /** The reads of the shared live hook (useLiveEventQuery), whose socket keeps it up to date. */
  reader: EventReader,
  state: EventSearchState,
  zone: string,
  /** The user may play recordings (`searchPage`). */
  mayPlay = true,
): EventSearch {
  const [attempt, setAttempt] = useState(0);
  const key = `${JSON.stringify(state)}#${String(attempt)}`;
  const [held, setHeld] = useState<Held | null>(null);
  const [loadingFor, setLoadingFor] = useState<string | null>(null);
  const loadingMore = loadingFor === key;
  const [moreFailed, setMoreFailed] = useState<{ key: string; error: unknown } | null>(null);
  const latest = useRef({ held, loadingMore, key });
  useEffect(() => {
    latest.current = { held, loadingMore, key };
  });

  /**
   * The refreshes of the top asked so far. The results answer the ones asked before their own ask
   * (`Held.upTo`); one asked later, while another search was loading or another refresh was on its
   * way, is made once the results of the search shown now are in, so no new event is lost.
   */
  const asks = useRef(0);
  const [asked, setAsked] = useState(0);

  useEffect(() => {
    let current = true;
    const { from: fromIso, to: toIso } = askedRange(state, Date.now(), zone);
    // Every event type or every camera cleared: nothing to ask for (the answer is made below).
    if (searchesNothing(state)) return;
    const upTo = asks.current;
    searchPage(reader, state, queryOf(state, fromIso, toIso), mayPlay).then(
      (page) => {
        if (!current) return;
        setHeld({
          key,
          state,
          items: page.items,
          next: page.next ?? null,
          total: page.total ?? null,
          from: fromIso,
          to: toIso,
          failed: null,
          fresh: NONE_FRESH,
          upTo,
        });
      },
      (error: unknown) => {
        if (!current) return;
        setHeld({
          key,
          state,
          items: [],
          next: null,
          total: null,
          from: fromIso,
          to: toIso,
          failed: error,
          fresh: NONE_FRESH,
          upTo,
        });
      },
    );
    return () => {
      current = false;
    };
    // The state is in the key.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [reader, key, zone, mayPlay]);

  const more = useCallback(() => {
    const { held: now, loadingMore: busy, key: wanted } = latest.current;
    if (now === null || busy || now.key !== wanted || now.next === null || now.failed !== null)
      return;
    const base = now;
    const next = now.next;
    setLoadingFor(base.key);
    setMoreFailed(null);
    searchPage(
      reader,
      base.state,
      {
        ...queryOf(base.state, base.from, base.to),
        before: next,
      },
      mayPlay,
    ).then(
      (page) => {
        setHeld((last) => {
          // The same search, and the same end of it (a refresh of the top can start the list over).
          if (last?.key !== base.key || last.next !== next) return last;
          // A late event can come on a second page too: no result is kept twice.
          const seen = new Set(last.items.map((hit) => hit.event.id));
          return {
            ...last,
            items: [...last.items, ...page.items.filter((hit) => !seen.has(hit.event.id))],
            next: page.next ?? null,
          };
        });
        setLoadingFor(null);
      },
      (error: unknown) => {
        setMoreFailed({ key: base.key, error });
        setLoadingFor(null);
      },
    );
  }, [reader, mayPlay]);

  const reload = useCallback(() => {
    setAttempt((count) => count + 1);
  }, []);

  const refreshTop = useCallback(() => {
    asks.current += 1;
    setAsked(asks.current);
  }, []);
  // One refresh of the top at a time, made once the results shown are the search's own and loaded:
  // asks while one is on the way, or while a new search loads, make one more after it.
  const topAsk = useRef({ busy: false, gaveUpAt: 0 });
  const [settled, setSettled] = useState(0);
  useEffect(() => {
    const ask = topAsk.current;
    if (held === null || held.key !== key || held.failed !== null || ask.busy) return;
    if (held.upTo >= asked || ask.gaveUpAt >= asked) return;
    const base = held;
    const upTo = asks.current;
    ask.busy = true;
    // The start stays where the first page put it; a relative range's end is now again.
    const toIso = askedRange(base.state, Date.now(), zone).to;
    searchPage(
      reader,
      base.state,
      queryOf(base.state, base.from, toIso > base.to ? toIso : base.to),
      mayPlay,
    ).then(
      (page) => {
        // Results of another search ask for themselves (their own `upTo`).
        setHeld((last) =>
          last?.key !== base.key || last.failed !== null
            ? last
            : { ...last, ...mergeTop(last, page), upTo: Math.max(last.upTo, upTo) },
        );
        ask.busy = false;
        setSettled((count) => count + 1);
      },
      () => {
        // A refresh that failed leaves the results as they are; the next new event asks again.
        ask.busy = false;
        ask.gaveUpAt = upTo;
        setSettled((count) => count + 1);
      },
    );
  }, [reader, zone, mayPlay, held, key, asked, settled]);

  if (searchesNothing(state)) {
    // Nothing asked (every type or camera cleared, or the Events page reading the feed): the last
    // results go, so a later search starts from its own first page, never from them dimmed.
    if (held !== null) setHeld(null);
    return {
      status: 'ready',
      stale: false,
      items: [],
      total: { count: 0, more: false },
      hasMore: false,
      error: null,
      loadingMore: false,
      moreError: null,
      more,
      reload,
      refreshTop,
      fresh: NONE_FRESH,
    };
  }

  // While a new search loads, the last one's results stay (stale) and are swapped when the new page lands.
  const stale = held !== null && held.key !== key;
  const failed = held !== null && held.failed !== null;
  const status = held === null || (stale && failed) ? 'loading' : failed ? 'failed' : 'ready';
  const shown = status === 'ready' ? held : null;
  return {
    status,
    stale: status === 'ready' && stale,
    items: shown?.items ?? [],
    total: shown?.total ?? null,
    hasMore: shown !== null && !stale && shown.next !== null,
    error: held?.failed ?? null,
    loadingMore,
    moreError: moreFailed?.key === key ? moreFailed.error : null,
    more,
    reload,
    refreshTop,
    fresh: shown?.fresh ?? NONE_FRESH,
  };
}
