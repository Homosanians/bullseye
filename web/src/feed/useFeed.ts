import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { FeedFilter, FeedGroup, FeedRow, FeedShow } from '../api/types';
import { useLiveEventQuery } from '../events/liveEvents';
import type { ZoneClock } from '../screens/zoneClock';
import { type FeedTime, filterFor, scopedFilter, timeRange } from './feedRows';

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
  /** Why it failed, while `failed` (the connection state tells a box that is away). */
  error: unknown;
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
  error: unknown;
}

const fresh = (key: string): Held => ({
  key,
  rows: [],
  groups: [],
  before: undefined,
  loading: false,
  failed: false,
  error: null,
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
  /** The sheet's time, read at each ask on the box's days (`clock`); any time by default; or a custom range. */
  time: FeedTime | { from: number; to: number } = 'any',
  clock: Pick<ZoneClock, 'day'> | null = null,
  /**
   * The end of the day played (Playback): the list reads up to it, newest first, so that day heads
   * it in one ask and no newer page is read to reach it. Null: up to now.
   */
  upTo: number | null = null,
): Feed {
  // Read through the shared live hook: it hears the events socket (`heard` and `resync` below).
  const live = useRef<{ heard: (event: { cameraId: string | null }) => void; resync: () => void }>({
    heard: () => undefined,
    resync: () => undefined,
  });
  const reader = useLiveEventQuery({
    enabled,
    onEvent: (event) => {
      live.current.heard(event);
    },
    onResync: () => {
      live.current.resync();
    },
  });
  const asked = useMemo(
    () => filterFor(show, scopedFilter(filter, cameras)),
    [show, filter, cameras],
  );
  // The time by its value: a custom range made again with the same instants is the same time.
  const timeKey = JSON.stringify(time);
  const key = `${show}|${timeKey}|${String(upTo)}|${JSON.stringify(asked)}`;
  const clockRef = useRef(clock);
  useEffect(() => {
    clockRef.current = clock;
  });
  const when = useCallback(() => {
    const at = clockRef.current;
    const asked = JSON.parse(timeKey) as FeedTime | { from: number; to: number };
    const range: { from?: string; to?: string } =
      (at === null ? null : timeRange(asked, Date.now(), at)) ?? {};
    return upTo === null || range.to !== undefined
      ? range
      : { ...range, to: new Date(upTo).toISOString() };
  }, [timeKey, upTo]);
  const [held, setHeld] = useState<Held>(() => fresh(key));
  const current = held.key === key ? held : fresh(key);
  if (held.key !== key) setHeld(current);
  const ticket = useRef(0);
  const refreshTicket = useRef(0);

  /**
   * The first page again (a new event on the socket): its rows go in at their place, the rows held
   * already are replaced, and the later pages read stay with their cursor.
   */
  const refresh = useCallback(() => {
    const mine = ++refreshTicket.current;
    reader.feed(show, asked, { ...when(), limit: FEED_PAGE }).then(
      (page) => {
        if (mine !== refreshTicket.current) return;
        setHeld((last) => {
          if (last.key !== key) return last;
          if (last.rows.length === 0) {
            return {
              ...last,
              rows: page.items,
              groups: page.groups ?? [],
              before: page.next ?? null,
            };
          }
          const top = new Set(page.items.map((row) => row.id));
          const rest = last.rows.filter((row) => !top.has(row.id));
          return {
            ...last,
            rows: [...page.items, ...rest],
            groups: page.groups ?? last.groups,
            // Pages below the first were read: their cursor stands. Only the first: the new one's.
            before: last.rows.length > page.items.length ? last.before : (page.next ?? null),
          };
        });
      },
      () => {
        // A refresh that failed leaves the list as it is; the next new event asks again.
      },
    );
  }, [reader, show, asked, key, when]);

  const read = useCallback(
    (before: string | undefined) => {
      const mine = ++ticket.current;
      const refreshes = refreshTicket.current;
      reader.feed(show, asked, { ...when(), limit: FEED_PAGE, ...(before ? { before } : {}) }).then(
        (page) => {
          if (mine !== ticket.current) return;
          // A new event came while the first page was on its way: that page may be older than the
          // refresh it made, and replaces it below, so the first page is asked once more after it.
          if (before === undefined && refreshTicket.current !== refreshes) refresh();
          setHeld((last) => {
            if (last.key !== key) return last;
            // A refresh may have put rows of this page in already: each row is held once.
            const seen = new Set(last.rows.map((row) => row.id));
            const rows =
              before === undefined
                ? page.items
                : [...last.rows, ...page.items.filter((row) => !seen.has(row.id))];
            return {
              key,
              rows,
              groups: before === undefined ? (page.groups ?? []) : last.groups,
              before: page.next ?? null,
              loading: false,
              failed: false,
              error: null,
            };
          });
        },
        (error: unknown) => {
          if (mine !== ticket.current) return;
          setHeld((last) =>
            last.key === key ? { ...last, loading: false, failed: true, error } : last,
          );
        },
      );
    },
    [reader, show, asked, key, when, refresh],
  );

  // The first page as soon as the list is open, and again for another choice or filter.
  useEffect(() => {
    if (enabled) read(undefined);
  }, [enabled, read]);

  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const inScope = useMemo(() => (cameras === null ? null : new Set(cameras)), [cameras]);
  // An event of these cameras, new or changed (the same id), reads the first page again.
  const heard = (event: { cameraId: string | null }) => {
    if (inScope !== null && (event.cameraId === null || !inScope.has(event.cameraId))) return;
    if (timer.current !== null) return;
    timer.current = setTimeout(() => {
      timer.current = null;
      refresh();
    }, FEED_REFRESH_MS);
  };
  // The socket or the server came back: the rows shown are read again, the pages below kept. A
  // failed page is not: the list's LoadFailure asks for it again when the server answers, once.
  const resync = () => {
    if (!current.failed) refresh();
  };
  useEffect(() => {
    live.current = { heard, resync };
  });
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
    rows: enabled
      ? inScope === null
        ? current.rows
        : current.rows.filter((row) => row.cameraId !== null && inScope.has(row.cameraId))
      : [],
    groups: enabled ? current.groups : [],
    loading: enabled && current.loading,
    done: enabled && current.before === null && !current.failed,
    failed: enabled && current.failed,
    error: enabled && current.failed ? current.error : null,
    more,
  };
}
