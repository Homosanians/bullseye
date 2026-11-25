import { useEffect, useRef, useState } from 'react';
import { useReconnected } from '../api/connection';

/** How many matching rows one "page" of the logs aims for, and how many the server is asked for at once. */
export const PAGE_SIZE = pageSize();

/** 50; the mocked build takes `?logPage=<n>`, so a browser test can reach "Load more" with the demo's few rows. */
function pageSize(): number {
  if (import.meta.env.VITE_API_MOCK === '1') {
    const asked = Number(new URLSearchParams(window.location.search).get('logPage'));
    if (Number.isInteger(asked) && asked >= 1 && asked <= 500) return asked;
  }
  return 50;
}
/** The most requests one page may take when the filters leave few rows in each answer. */
const MAX_REQUESTS = 5;

export interface Scanned<T> {
  rows: T[];
  /** The id to pass as `before` for the next page; null when the log has ended. */
  cursor: string | null;
}

/**
 * Reads the log from `before` until `want` rows pass `keep`, or the log ends. Paging is by the
 * id of the last row read, never by an offset. An answer can hold fewer rows than asked for
 * without the log having ended (the server hides rows a restricted user may not see, or a filter
 * kept few), so only an answer with neither rows nor a `next` ends the scan.
 */
export async function scan<T extends { id: string }>(
  fetchPage: (before: string | undefined) => Promise<{ items: T[]; next?: string }>,
  keep: (row: T) => boolean,
  before: string | undefined,
  want = PAGE_SIZE,
): Promise<Scanned<T>> {
  const rows: T[] = [];
  let cursor = before;
  for (let request = 0; request < MAX_REQUESTS; request++) {
    const { items, next } = await fetchPage(cursor);
    // The server's own cursor says where its scan stopped (past rows this user may not see);
    // without one, the last row read. A cursor that did not move is an end, or this would loop.
    const after = next ?? items[items.length - 1]?.id;
    rows.push(...items.filter(keep));
    if (after === undefined || after === cursor) return { rows, cursor: null };
    cursor = after;
    if (rows.length >= want) break;
  }
  return { rows, cursor: cursor ?? null };
}

export type ListState<T> =
  | { status: 'idle' }
  | { status: 'loading' }
  | { status: 'failed'; error: unknown }
  | { status: 'ready'; rows: T[]; cursor: string | null };

type Held<T> = { key: string; value: ListState<T> };

/**
 * A log list that loads again whenever `key` changes, and pages on with `more`. `load` and `keep`
 * are read fresh at each call. A late answer to an older key is dropped.
 */
export function useScannedList<T extends { id: string }>(
  enabled: boolean,
  key: string,
  load: (before: string | undefined) => Promise<{ items: T[]; next?: string }>,
  keep: (row: T) => boolean,
) {
  const [held, setHeld] = useState<Held<T>>({ key: '', value: { status: 'idle' } });
  const [loadingMore, setLoadingMore] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const latest = useRef({ load, keep, key });
  useEffect(() => {
    latest.current = { load, keep, key };
  });

  const fullKey = `${key}#${attempt}`;
  useEffect(() => {
    if (!enabled) return;
    let current = true;
    scan(latest.current.load, latest.current.keep, undefined).then(
      (page) => {
        if (current) setHeld({ key: fullKey, value: { status: 'ready', ...page } });
      },
      (error: unknown) => {
        if (current) setHeld({ key: fullKey, value: { status: 'failed', error } });
      },
    );
    return () => {
      current = false;
    };
  }, [enabled, fullKey]);

  const state: ListState<T> = !enabled
    ? { status: 'idle' }
    : held.key === fullKey
      ? held.value
      : { status: 'loading' };

  /** A failed "Load more" keeps the rows that are there and says so beside them. */
  const [moreFailed, setMoreFailed] = useState<{ key: string; error: unknown } | null>(null);

  /** Reads the first page again without blanking the list, as after a reconnect. */
  const refresh = () => {
    if (!enabled) return;
    scan(latest.current.load, latest.current.keep, undefined).then(
      (page) => {
        setHeld((last) =>
          last.key === fullKey ? { key: fullKey, value: { status: 'ready', ...page } } : last,
        );
      },
      () => undefined,
    );
  };
  // The box answers again after a restart: rows that are shown are read again, without a blank
  // (a failed first load loads again through its LoadFailure).
  useReconnected(() => {
    if (held.value.status === 'ready') refresh();
  });

  const more = () => {
    if (state.status !== 'ready' || state.cursor === null || loadingMore) return;
    const cursor = state.cursor;
    setMoreFailed(null);
    setLoadingMore(true);
    scan(latest.current.load, latest.current.keep, cursor).then(
      (page) => {
        setLoadingMore(false);
        setHeld((last) => {
          if (last.key !== fullKey || last.value.status !== 'ready') return last;
          const have = new Set(last.value.rows.map((row) => row.id));
          return {
            key: last.key,
            value: {
              status: 'ready',
              rows: [...last.value.rows, ...page.rows.filter((row) => !have.has(row.id))],
              cursor: page.cursor,
            },
          };
        });
      },
      (error: unknown) => {
        setLoadingMore(false);
        setMoreFailed({ key: fullKey, error });
      },
    );
  };

  /** Puts an event from the stream at the top, or replaces the row it updates. */
  const put = (row: T) => {
    setHeld((last) => {
      if (last.value.status !== 'ready') return last;
      const rows = last.value.rows;
      const at = rows.findIndex((existing) => existing.id === row.id);
      return {
        key: last.key,
        value: {
          ...last.value,
          rows: at < 0 ? [row, ...rows] : rows.map((existing, i) => (i === at ? row : existing)),
        },
      };
    });
  };

  return {
    state,
    loadingMore,
    more,
    moreError: moreFailed?.key === fullKey ? moreFailed.error : null,
    refresh,
    put,
    retry: () => {
      setAttempt((count) => count + 1);
    },
  };
}
