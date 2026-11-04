import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import type { FeedFilter, FeedGroup, FeedRow, FeedShow } from '../api/types';
import { useEventStream } from '../screens/logsData';
import { filterFor, scopedFilter } from './feedRows';

/** How many rows one page of the list asks for. */
export const FEED_PAGE = 50;
/** The wait after a new event before the first page is read again (a burst is one read). */
export const FEED_REFRESH_MS = 2000;

export interface Feed {
  /** The rows read so far, in the server's order: urgent alerts first, then the newest. */
  rows: FeedRow[];
  /** The alerts' counts per rule, of the first page. */
  groups: FeedGroup[];
  loading: boolean;
  /** Every row has been read. */
  done: boolean;
  /** The last page failed; `more` asks for it again. */
  failed: boolean;
  /** The next page, unless one is on its way or every row is read. */
  more: () => void;
}

interface Held {
  key: string;
  rows: FeedRow[];
  groups: FeedGroup[];
  before: string | undefined | null;
  loading: boolean;
  failed: boolean;
}

const fresh = (key: string): Held => ({
  key,
  rows: [],
  groups: [],
  before: undefined,
  loading: false,
  failed: false,
});

/**
 * One list of the feed: Alerts, Detections or All events under the one filter, over
 * a set of cameras (one camera's panel, the grid's) or every camera the user sees (null). Read a
 * page at a time with the server's cursor; a new event on the socket reads the first page again,
 * so a new alert comes in at its place (urgent first) without a reload.
 */
export function useFeed(
  show: FeedShow,
  filter: FeedFilter,
  cameras: readonly string[] | null,
  enabled: boolean,
): Feed {
  const api = useApi();
  const asked = useMemo(
    () => filterFor(show, scopedFilter(filter, cameras)),
    [show, filter, cameras],
  );
  const key = `${show}|${JSON.stringify(asked)}`;
  const [held, setHeld] = useState<Held>(() => fresh(key));
  const current = held.key === key ? held : fresh(key);
  if (held.key !== key) setHeld(current);
  const ticket = useRef(0);

  const read = useCallback(
    (before: string | undefined) => {
      const mine = ++ticket.current;
      api.getFeed(show, asked, { limit: FEED_PAGE, ...(before ? { before } : {}) }).then(
        (page) => {
          if (mine !== ticket.current) return;
          setHeld((last) => {
            if (last.key !== key) return last;
            const rows = before === undefined ? page.items : [...last.rows, ...page.items];
            return {
              key,
              rows,
              groups: before === undefined ? (page.groups ?? []) : last.groups,
              before: page.next ?? null,
              loading: false,
              failed: false,
            };
          });
        },
        () => {
          if (mine !== ticket.current) return;
          setHeld((last) => (last.key === key ? { ...last, loading: false, failed: true } : last));
        },
      );
    },
    [api, show, asked, key],
  );

  // The first page as soon as the list is open, and again for another choice or filter.
  useEffect(() => {
    if (enabled) read(undefined);
  }, [enabled, read]);

  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const inScope = useMemo(() => (cameras === null ? null : new Set(cameras)), [cameras]);
  const onEvent = useCallback(
    (event: { cameraId: string | null }) => {
      if (inScope !== null && (event.cameraId === null || !inScope.has(event.cameraId))) return;
      if (timer.current !== null) return;
      timer.current = setTimeout(() => {
        timer.current = null;
        read(undefined);
      }, FEED_REFRESH_MS);
    },
    [inScope, read],
  );
  const onResync = useCallback(() => {
    read(undefined);
  }, [read]);
  useEventStream(enabled, api.eventsSocketUrl(), onEvent, onResync);
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
      timer.current = null;
    },
    [],
  );

  const more = useCallback(() => {
    if (current.loading || current.before === null) return;
    setHeld((last) => (last.key === key ? { ...last, loading: true, failed: false } : last));
    // A failed first page is asked for again from the top.
    read(current.rows.length === 0 ? undefined : (current.before ?? current.rows.at(-1)?.id));
  }, [current.loading, current.before, current.rows, read, key]);

  return {
    rows: enabled ? current.rows : [],
    groups: enabled ? current.groups : [],
    loading: enabled && current.loading,
    done: enabled && current.before === null && !current.failed,
    failed: enabled && current.failed,
    more,
  };
}
