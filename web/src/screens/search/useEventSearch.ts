import { useCallback, useEffect, useRef, useState } from 'react';
import type { ApiClient } from '../../api/client';
import type { BoxEventModel, EventClass, EventHit } from '../../api/types';
import { isCameraStatus } from '../../events/eventWords';
import { rangeOf, type EventSearchState } from './searchAddress';

/** One page of the search; the server allows 200 at most. */
export const PAGE_SIZE = 50;
/** At most this many results are kept on the page (D14); past it the person narrows the search. */
export const KEEP_MAX = 500;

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
  /** The range, fixed when the first page was asked, so that the pages that follow ask the same. */
  from: string;
  to: string;
  /** The page is full: more exists that is not kept. */
  capped: boolean;
  failed: unknown;
}

export interface EventSearch {
  /** `loading`: nothing to show yet (the first load). `ready` with `stale`: a new search is loading and the results are the last one's. */
  status: 'loading' | 'ready' | 'failed';
  stale: boolean;
  items: readonly EventHit[];
  total: SearchTotal | null;
  /** More pages exist and can be loaded. */
  hasMore: boolean;
  capped: boolean;
  error: unknown;
  loadingMore: boolean;
  moreError: unknown;
  more: () => void;
  /** Asks again from the top. */
  reload: () => void;
}

/**
 * Whether a new event counts in the banner as a result the search would return: a detection by
 * the classes known now (the server's own events never; a camera kind by the server's class, or,
 * before the server has classed it, by the fallback: a camera's own vendor topic is status until
 * the server says otherwise). Asked again each time the count is worked out, so that an alarm
 * counts once its class arrives.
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
 * events never do. Whether a camera kind is a detection is `countsAsNew`, asked when the banner is
 * counted. For the banner of new results only: what the person may see is the server's decision.
 */
export function eventMatches(
  event: BoxEventModel,
  state: EventSearchState,
  now: number,
  zone: string,
): boolean {
  if (state.none === true) return false;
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
  // A relative range ends now, and an event is new: only a fixed end (a custom range, yesterday) bounds it.
  const fixedEnd = typeof state.range !== 'string' || state.range === 'yesterday';
  return !fixedEnd || start < to;
}

/** The search of events, paged by cursor. Changing the state or asking again starts from the top. */
export function useEventSearch(api: ApiClient, state: EventSearchState, zone: string): EventSearch {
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

  useEffect(() => {
    let current = true;
    const { from, to } = rangeOf(state.range, Date.now(), zone);
    const fromIso = new Date(from).toISOString();
    const toIso = new Date(to).toISOString();
    // Every event type cleared: nothing to ask for (the answer is made below).
    if (state.none === true) return;
    api
      .searchEvents({
        from: fromIso,
        to: toIso,
        cameras: state.cameras,
        sources: state.sources,
        types: state.types,
        limit: PAGE_SIZE,
      })
      .then(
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
            capped: false,
            failed: null,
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
            capped: false,
            failed: error,
          });
        },
      );
    return () => {
      current = false;
    };
    // The state is in the key.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, key, zone]);

  const more = useCallback(() => {
    const { held: now, loadingMore: busy, key: wanted } = latest.current;
    if (now === null || busy || now.key !== wanted || now.next === null || now.failed !== null)
      return;
    const base = now;
    const next = now.next;
    setLoadingFor(base.key);
    setMoreFailed(null);
    api
      .searchEvents({
        from: base.from,
        to: base.to,
        cameras: base.state.cameras,
        sources: base.state.sources,
        types: base.state.types,
        before: next,
        limit: PAGE_SIZE,
      })
      .then(
        (page) => {
          setHeld((last) => {
            if (last?.key !== base.key) return last;
            // A late event can come on a second page too: no result is kept twice.
            const seen = new Set(last.items.map((hit) => hit.event.id));
            const merged = [...last.items, ...page.items.filter((hit) => !seen.has(hit.event.id))];
            const over = merged.length >= KEEP_MAX;
            return {
              ...last,
              items: merged.slice(0, KEEP_MAX),
              next: over ? null : (page.next ?? null),
              capped: over && (merged.length > KEEP_MAX || page.next !== undefined),
            };
          });
          setLoadingFor(null);
        },
        (error: unknown) => {
          setMoreFailed({ key: base.key, error });
          setLoadingFor(null);
        },
      );
  }, [api]);

  const reload = useCallback(() => {
    setAttempt((count) => count + 1);
  }, []);

  if (state.none === true) {
    return {
      status: 'ready',
      stale: false,
      items: [],
      total: { count: 0, more: false },
      hasMore: false,
      capped: false,
      error: null,
      loadingMore: false,
      moreError: null,
      more,
      reload,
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
    capped: shown?.capped ?? false,
    error: held?.failed ?? null,
    loadingMore,
    moreError: moreFailed?.key === key ? moreFailed.error : null,
    more,
    reload,
  };
}
