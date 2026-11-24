import { useCallback, useEffect, useMemo, useSyncExternalStore } from 'react';
import type { ApiClient } from '../api/client';
import { useReconnected } from '../api/connection';
import { useApi } from '../api/context';
import type { ModesView } from '../api/types';

export type { ModesView } from '../api/types';

/** How often a mounted reader asks again: another user's switch shows within half a minute. */
export const MODES_POLL_MS = 30_000;
/** After the hour a change is due, ask this much later, so the server has made it. */
const AFTER_CHANGE_MS = 2_000;
/** The longest a timer is armed for (a browser's limit is about 24.8 days). */
const LONGEST_TIMER_MS = 24 * 3_600_000;

interface Store {
  view: ModesView | null;
  failed: boolean;
  error: unknown;
  listeners: Set<() => void>;
  readers: number;
  asking: Promise<void> | null;
  poll: number | null;
  due: number | null;
  /** Counts the answers taken from changes: a read sent before one is out of date. */
  changes: number;
}

/**
 * One store per client: the top bar's mode button and Settings › Modes read the same answer, so a
 * switch or a schedule saved in one shows in the other at once, without waiting for a poll.
 */
const stores = new WeakMap<ApiClient, Store>();

function storeOf(api: ApiClient): Store {
  let store = stores.get(api);
  if (!store) {
    store = {
      view: null,
      failed: false,
      error: null,
      listeners: new Set(),
      readers: 0,
      asking: null,
      poll: null,
      due: null,
      changes: 0,
    };
    stores.set(api, store);
  }
  return store;
}

function tell(store: Store) {
  for (const listener of store.listeners) listener();
}

/** Arms one timer for the next change the answer foresees: a switch's end or the schedule's next hour. */
function armDue(api: ApiClient, store: Store) {
  if (store.due !== null) window.clearTimeout(store.due);
  store.due = null;
  if (store.readers === 0 || store.view === null) return;
  const at = [store.view.active.until, store.view.nextChange]
    .filter((iso): iso is string => iso !== null)
    .map((iso) => Date.parse(iso))
    .filter((ms) => !Number.isNaN(ms))
    .sort((a, b) => a - b)[0];
  if (at === undefined) return;
  const wait = Math.min(LONGEST_TIMER_MS, Math.max(0, at - Date.now()) + AFTER_CHANGE_MS);
  store.due = window.setTimeout(() => {
    store.due = null;
    void ask(api, store);
  }, wait);
}

function take(api: ApiClient, store: Store, view: ModesView) {
  store.view = view;
  store.failed = false;
  store.error = null;
  armDue(api, store);
  tell(store);
}

function ask(api: ApiClient, store: Store): Promise<void> {
  if (store.asking) return store.asking;
  const sentAfter = store.changes;
  store.asking = api.getModes().then(
    (view) => {
      store.asking = null;
      // A change answered while this read was on its way is newer than it.
      if (store.changes === sentAfter) take(api, store, view);
    },
    (error: unknown) => {
      store.asking = null;
      // A failed read keeps the last answer on screen; only a first read that fails says so.
      if (store.view === null) {
        store.failed = true;
        store.error = error;
        tell(store);
      }
    },
  );
  return store.asking;
}

export interface ModesState {
  /** The last answer; null until the first. */
  data: ModesView | null;
  /** The first read failed (a later failure keeps the last answer). */
  failed: boolean;
  /** Why the first read failed, while `failed`; null otherwise. */
  error: unknown;
  /** Asks again now. */
  refresh: () => void;
  /** Takes an answer the server gave to a change (a switch, a schedule saved) as the mode now. */
  apply: (view: ModesView) => void;
}

/**
 * Home and Away as the server has it (`GET modes`), shared by every reader on the page. While any
 * reader is mounted it asks again every half minute, when Bullseye answers again after a drop (as
 * the health indicator does), and just after the next change the answer foresees.
 */
export function useModes(): ModesState {
  const api = useApi();
  const subscribe = useCallback((listener: () => void) => listen(api, listener), [api]);
  const data = useSyncExternalStore(subscribe, () => storeOf(api).view);
  const failed = useSyncExternalStore(subscribe, () => storeOf(api).failed);
  const error = useSyncExternalStore(subscribe, () => storeOf(api).error);

  useEffect(() => join(api), [api]);

  useReconnected(() => {
    void ask(api, storeOf(api));
  });

  return useMemo(
    () => ({
      data,
      failed,
      error,
      refresh: () => {
        retry(api);
      },
      apply: (view: ModesView) => {
        applyChange(api, view);
      },
    }),
    [api, data, failed, error],
  );
}

function listen(api: ApiClient, listener: () => void): () => void {
  const store = storeOf(api);
  store.listeners.add(listener);
  return () => {
    store.listeners.delete(listener);
  };
}

/** A reader mounts: the first starts the polling. Returns its leaving, the last stopping it. */
function join(api: ApiClient): () => void {
  const store = storeOf(api);
  store.readers += 1;
  if (store.readers === 1) {
    void ask(api, store);
    store.poll = window.setInterval(() => {
      void ask(api, store);
    }, MODES_POLL_MS);
  }
  return () => {
    store.readers -= 1;
    if (store.readers > 0) return;
    if (store.poll !== null) window.clearInterval(store.poll);
    if (store.due !== null) window.clearTimeout(store.due);
    store.poll = null;
    store.due = null;
  };
}

function retry(api: ApiClient) {
  const store = storeOf(api);
  if (store.failed) {
    store.failed = false;
    store.error = null;
    tell(store);
  }
  void ask(api, store);
}

function applyChange(api: ApiClient, view: ModesView) {
  const store = storeOf(api);
  store.changes += 1;
  take(api, store, view);
}
