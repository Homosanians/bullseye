import { useEffect, useMemo, useRef, useState } from 'react';
import type { ApiClient } from '../../api/client';
import type { BoxEventModel, EventClass, FeedFilter, FeedShow } from '../../api/types';
import { useFeed } from '../../feed/useFeed';
import type { FeedTime } from '../../feed/feedRows';
import { useEventStream } from '../logsData';
import type { ZoneClock } from '../zoneClock';
import type { EventSearchState } from '../search/searchAddress';
import {
  countsAsNew,
  eventMatches,
  hitOfRow,
  useEventSearch,
  type EventSearch,
} from '../search/useEventSearch';

const NONE_FRESH: ReadonlySet<string> = new Set();
const noop = () => undefined;

/**
 * A list of the feed as it is (Alerts, Detections, All events, a view), as results: the rows in
 * the server's order (urgent alerts first), each row once by its id, new ones read again by the
 * feed when an event arrives (`useFeed`). The feed counts no total. One of the Events page's two
 * sources of results; the other is `useLiveSearch`. E2's filters plug in here.
 */
export function useFeedResults(
  show: FeedShow,
  filter: FeedFilter,
  time: FeedTime | { from: number; to: number },
  clock: ZoneClock,
  /** Off while the other source is the page's: nothing is asked and no socket is open. */
  enabled = true,
  /**
   * The cameras the list keeps to (Alerts and Detections: the user's cameras, as the Alerts page
   * did), or null for every event the user sees, the server's own included (All events, as Search).
   * No camera at all lists nothing.
   */
  cameras: readonly string[] | null = null,
  /** The user may play recordings (`hitOfRow`). */
  mayPlay = true,
): EventSearch {
  const none = cameras !== null && cameras.length === 0;
  const feed = useFeed(show, filter, cameras, enabled && !none, time, clock);
  const items = useMemo(() => feed.rows.map((row) => hitOfRow(row, mayPlay)), [feed.rows, mayPlay]);
  // The rows that came after the first page shown play their arrival, as a search's do.
  const key = `${show}|${JSON.stringify(time)}|${JSON.stringify(filter)}`;
  const read = items.length > 0 || feed.done || none;
  const [first, setFirst] = useState<{ key: string; ids: ReadonlySet<string> } | null>(null);
  if (read && first?.key !== key) {
    setFirst({ key, ids: new Set(items.map((hit) => hit.event.id)) });
  }
  const seen = first?.key === key ? first.ids : null;
  const fresh = useMemo(
    () =>
      seen === null
        ? NONE_FRESH
        : new Set(items.filter((hit) => !seen.has(hit.event.id)).map((hit) => hit.event.id)),
    [items, seen],
  );
  const failedFirst = feed.failed && items.length === 0;
  return {
    status: failedFirst ? 'failed' : read ? 'ready' : 'loading',
    stale: false,
    items,
    total: null,
    hasMore: read && !none && !feed.done && !failedFirst,
    error: failedFirst ? (feed.error ?? new Error('The list could not be loaded')) : null,
    loadingMore: feed.loading,
    moreError:
      feed.failed && !failedFirst
        ? (feed.error ?? new Error('The list could not be loaded'))
        : null,
    more: feed.more,
    reload: feed.more,
    // The feed reads its first page again by itself when an event arrives.
    refreshTop: noop,
    fresh,
  };
}

/** An event that came on the socket after the search, waiting for its kind's class. */
interface Arrival {
  source: string;
  kind: string;
}

/**
 * A search over the conditions (Search's, over today's events-search route), kept up to date:
 * an event that matches, starts inside the range and is not in the list yet makes the newest page
 * be asked again, and what the server answers goes in at its place. Whether the person may see it
 * is the server's decision; this match only decides when to ask. An arrival that is not a
 * detection by the classes known now waits, and is asked about again when the classes change.
 */
export function useLiveSearch(
  api: ApiClient,
  state: EventSearchState,
  zone: string,
  classes: ReadonlyMap<string, EventClass>,
  note: (source: string, kind: string) => void,
  /** Off while the feed is the page's source: no socket is open (and `state` asks nothing). */
  enabled = true,
  /** The user may play recordings (`searchPage`). */
  mayPlay = true,
): EventSearch {
  const search = useEventSearch(api, state, zone, mayPlay);
  useEffect(() => {
    for (const hit of search.items) note(hit.event.source, hit.event.kind);
  }, [search.items, note]);

  const searchKey = JSON.stringify(state);
  const waiting = useRef<{ key: string; events: Map<string, Arrival> }>({
    key: '',
    events: new Map(),
  });
  const { refreshTop } = search;
  useEventStream(
    enabled,
    api.eventsSocketUrl(),
    (event: BoxEventModel) => {
      note(event.source, event.kind);
      if (!eventMatches(event, state, Date.now(), zone)) return;
      if (search.items.some((hit) => hit.event.id === event.id)) return;
      if (countsAsNew(classes, event)) {
        refreshTop();
        return;
      }
      if (waiting.current.key !== searchKey)
        waiting.current = { key: searchKey, events: new Map() };
      waiting.current.events.set(event.id, { source: event.source, kind: event.kind });
    },
    // Back after a drop: what came meanwhile was not said on the socket.
    refreshTop,
  );
  useEffect(() => {
    const { key, events } = waiting.current;
    if (key !== searchKey) return;
    const due = [...events].filter(([, event]) => countsAsNew(classes, event));
    if (due.length === 0) return;
    for (const [id] of due) events.delete(id);
    refreshTop();
  }, [classes, searchKey, refreshTop]);
  return search;
}
