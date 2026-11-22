import { createContext, useContext, useEffect, useRef, useSyncExternalStore } from 'react';

/*
 * Whether the box answers, for the whole app. While the box restarts (a deploy,
 * an update) every request fails at once; each screen saying so in red was alarming and told the
 * user nothing they could do. Instead the client reports here (`onReachability`):
 * - no answer at all is "unreachable", at once;
 * - a gateway's 502/503/504 with no answer of the box behind it is only a doubt: one heavy request
 *   a proxy timed out, or an empty 503 under load, says little. The light probe is asked at once,
 *   and only if it fails too is the box unreachable; otherwise that request's error is its own;
 * - any answer of the box, a 4xx included, is "reached".
 * While unreachable the app asks again by itself, 1, 2, 5 and 10 s apart, then every 10 s; the
 * first answer clears it and every screen reads its data again, once.
 */

/** What one request found: an answer, no answer, or a gateway's 5xx that the probe must confirm. */
export type Reachability = 'reached' | 'unreachable' | 'gateway';

/** The waits between tries; the last one repeats until the box answers. */
export const RETRY_DELAYS_MS = [1_000, 2_000, 5_000, 10_000] as const;

export interface ConnectionState {
  /** False from the first request the box did not answer until the first one it does. */
  reachable: boolean;
  /** The box came back running another version than this page: a reload gets it. */
  updated: boolean;
}

export interface ConnectionOptions {
  /** One light try (the health): resolves true when the box answered (whatever it said), false when it did not. */
  probe: () => Promise<boolean>;
  /** The version this page runs (its module script); null or absent: never compared. */
  version?: string | null;
  /** The version the box serves now, read after it comes back. */
  readVersion?: () => Promise<string | null>;
  /** Loads the new version; only ever called by the user's Reload. */
  reload?: () => void;
}

export interface Connection {
  getState: () => ConnectionState;
  subscribe: (listener: () => void) => () => void;
  /** What a request found: the client calls it for every answer, or for the lack of one. */
  report: (found: Reachability) => void;
  /** Tries at once (the "Try now" button); the waits go on from where they were. */
  retryNow: () => void;
  /** Called once each time the box answers again after it was unreachable. */
  onRecovered: (listener: () => void) => () => void;
  reload: () => void;
  dispose: () => void;
}

export function createConnection(options: ConnectionOptions): Connection {
  let state: ConnectionState = { reachable: true, updated: false };
  const listeners = new Set<() => void>();
  const recovered = new Set<() => void>();
  let timer: ReturnType<typeof setTimeout> | null = null;
  let step = 0;
  let trying = false;
  let checking = false;
  let disposed = false;

  const set = (next: Partial<ConnectionState>) => {
    state = { ...state, ...next };
    for (const listener of [...listeners]) listener();
  };

  const clear = () => {
    if (timer !== null) clearTimeout(timer);
    timer = null;
  };

  const schedule = () => {
    clear();
    if (disposed || state.reachable) return;
    const wait = RETRY_DELAYS_MS[Math.min(step, RETRY_DELAYS_MS.length - 1)] ?? 10_000;
    timer = setTimeout(() => {
      timer = null;
      step += 1;
      tryOnce();
    }, wait);
  };

  const tryOnce = () => {
    if (trying || disposed || state.reachable) return;
    trying = true;
    options.probe().then(
      (answered) => {
        trying = false;
        if (answered) report('reached');
        else schedule();
      },
      () => {
        trying = false;
        schedule();
      },
    );
  };

  const checkVersion = () => {
    const { version, readVersion } = options;
    if (version === undefined || version === null || readVersion === undefined) return;
    readVersion().then(
      (now) => {
        if (!disposed && now !== null && now !== version && !state.updated) set({ updated: true });
      },
      () => undefined,
    );
  };

  /** A gateway's 5xx while all seemed well: the probe says whether the box is really away. */
  const confirm = () => {
    if (checking || disposed || !state.reachable) return;
    checking = true;
    const away = () => {
      checking = false;
      report('unreachable');
    };
    options.probe().then((answered) => {
      if (answered) checking = false;
      else away();
    }, away);
  };

  function report(found: Reachability) {
    if (disposed) return;
    if (found === 'gateway') {
      confirm();
      return;
    }
    const reached = found === 'reached';
    if (reached === state.reachable) return;
    if (!reached) {
      step = 0;
      set({ reachable: false });
      schedule();
      return;
    }
    clear();
    set({ reachable: true });
    for (const listener of [...recovered]) listener();
    checkVersion();
  }

  return {
    getState: () => state,
    subscribe(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    report,
    retryNow() {
      if (state.reachable) return;
      clear();
      tryOnce();
    },
    onRecovered(listener) {
      recovered.add(listener);
      return () => {
        recovered.delete(listener);
      };
    },
    reload() {
      if (options.reload) options.reload();
      else window.location.reload();
    },
    dispose() {
      disposed = true;
      clear();
      listeners.clear();
      recovered.clear();
    },
  };
}

/** The module script an index.html loads: a build's assets are named by their content. */
export function pageVersionIn(html: string): string | null {
  const tag = /<script\b[^>]*\btype="module"[^>]*>/i.exec(html)?.[0];
  return tag === undefined ? null : (/\bsrc="([^"]+)"/i.exec(tag)?.[1] ?? null);
}

/** The app's connection; null where nothing reports (the public pages, most tests). */
export const ConnectionContext = createContext<Connection | null>(null);

const ALWAYS: ConnectionState = { reachable: true, updated: false };
const NOTHING = () => () => undefined;

/** The connection's state now, drawn again when it changes. */
export function useConnectionState(): ConnectionState {
  const connection = useContext(ConnectionContext);
  return useSyncExternalStore(
    connection?.subscribe ?? NOTHING,
    connection?.getState ?? (() => ALWAYS),
  );
}

/** Calls `onRecovered` each time the box answers again after it could not be reached. */
export function useReconnected(onRecovered: () => void): void {
  const connection = useContext(ConnectionContext);
  const latest = useRef(onRecovered);
  useEffect(() => {
    latest.current = onRecovered;
  });
  useEffect(() => {
    if (connection === null) return;
    return connection.onRecovered(() => {
      latest.current();
    });
  }, [connection]);
}
