import { useContext, useEffect, useRef, useState } from 'react';
import { ConnectionContext, useReconnected } from '../api/connection';
import { sessionLost } from '../api/sessionLost';
import { isAutotrackChange, isBoxEvent } from '../api/shapes';
import type { BoxEventModel, RecordingChange } from '../api/types';
import { LiveSocketContext } from '../video/context';
import { forgetFollowWords, noteAutotrack } from './ptz/followWords';
import { noteRecording } from './recordingWords';
import type { WebSocketLike } from '../video/liveStream';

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

/** The close code of a socket whose session ended (see `MEDIA_ROUTES` in types.ts). */
const CLOSE_SESSION_ENDED = 4401;

/** The closes of a socket whose box went away: going away (1001), no close at all (1006), a restart (1012). */
const BOX_GONE_CODES: ReadonlySet<number> = new Set([1001, 1006, 1012]);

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

/** A recording message the app can read: anything else is ignored, as a type it does not know is. */
function isRecordingChange(value: unknown): value is RecordingChange {
  if (typeof value !== 'object' || value === null) return false;
  const change = value as Record<string, unknown>;
  return (
    typeof change.cameraId === 'string' &&
    (change.role === 'main' || change.role === 'sub') &&
    (change.state === 'started' || change.state === 'stopped') &&
    typeof change.at === 'string'
  );
}

const FIRST_DELAY_MS = 500;
const MAX_DELAY_MS = 5000;

/**
 * The events socket while `enabled`: calls `onEvent` for every event message, and `onResync`
 * when a connection came back after a drop (events may have been missed). It reconnects with a
 * growing wait, and a session that ended (4401) goes through the session flow instead. The socket
 * is closed when the screen goes away.
 */
export function useEventStream(
  enabled: boolean,
  url: string,
  onEvent: (event: BoxEventModel) => void,
  onResync: () => void,
  onRecording?: (change: RecordingChange) => void,
) {
  const factory = useContext(LiveSocketContext);
  const connection = useContext(ConnectionContext);
  const latest = useRef({ onEvent, onResync, onRecording });
  useEffect(() => {
    latest.current = { onEvent, onResync, onRecording };
  });

  useEffect(() => {
    if (!enabled) return;
    const create = factory ?? ((address: string) => new WebSocket(address) as WebSocketLike);
    let stopped = false;
    let socket: WebSocketLike | null = null;
    let timer: ReturnType<typeof setTimeout> | null = null;
    let failures = 0;
    let dropped = false;

    const connect = () => {
      const opened = create(url);
      socket = opened;
      let wasOpen = false;
      opened.onopen = () => {
        wasOpen = true;
        connection?.report('reached');
        failures = 0;
        if (dropped) {
          dropped = false;
          // A follow's end said while the socket was down would leave its badge on: what was said is forgotten.
          forgetFollowWords();
          latest.current.onResync();
        }
      };
      opened.onmessage = (message) => {
        if (typeof message.data !== 'string') return;
        let parsed: unknown;
        try {
          parsed = JSON.parse(message.data);
        } catch {
          return;
        }
        if (
          typeof parsed === 'object' &&
          parsed !== null &&
          'type' in parsed &&
          parsed.type === 'event' &&
          'event' in parsed &&
          isBoxEvent(parsed.event)
        ) {
          latest.current.onEvent(parsed.event);
        } else if (
          typeof parsed === 'object' &&
          parsed !== null &&
          'type' in parsed &&
          parsed.type === 'recording' &&
          'recording' in parsed &&
          isRecordingChange(parsed.recording)
        ) {
          // Every socket keeps the page's word of each camera's recording (recordingWords.ts).
          noteRecording(parsed.recording);
          latest.current.onRecording?.(parsed.recording);
        } else if (
          typeof parsed === 'object' &&
          parsed !== null &&
          'type' in parsed &&
          parsed.type === 'autotrack' &&
          'autotrack' in parsed &&
          isAutotrackChange(parsed.autotrack)
        ) {
          // Every socket keeps the page's word of each camera's follow, for the Following badge (ptz/followWords.ts).
          noteAutotrack(parsed.autotrack);
        }
      };
      opened.onclose = ({ code }) => {
        if (stopped) return;
        socket = null;
        if (code === CLOSE_SESSION_ENDED) {
          // Connecting again would be refused; the session check says what the user sees.
          sessionLost.raise();
          return;
        }
        // An open socket the box dropped (it stops, restarts, or the network went): the app
        // reconnects (api/connection.ts). A close the box chose, as 4002, is an answer of the box.
        if (wasOpen && BOX_GONE_CODES.has(code)) connection?.report('unreachable');
        dropped = true;
        // 4002 (too slow) and any other close alike: connect again after a growing wait.
        const delay = Math.min(FIRST_DELAY_MS * 2 ** failures, MAX_DELAY_MS);
        failures += 1;
        timer = setTimeout(connect, delay);
      };
    };
    connect();

    return () => {
      stopped = true;
      if (timer !== null) clearTimeout(timer);
      socket?.close();
    };
  }, [enabled, url, factory, connection]);
}
