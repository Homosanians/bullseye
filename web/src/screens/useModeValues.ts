import { useCallback, useEffect, useMemo, useSyncExternalStore } from 'react';
import { ApiError, type ApiClient } from '../api/client';
import { useApi } from '../api/context';
import { MODE_IDS, type ModeSettingValues, type ModeSettingsView } from '../api/types';

/** Each mode's own values, by mode id: Home's and Away's. */
export type ModeValues = Readonly<Record<string, ModeSettingValues>>;

interface Store {
  values: ModeValues | null;
  /** The reader may not read them (403: not an admin); nothing is shown, and nothing is asked again. */
  forbidden: boolean;
  failed: boolean;
  listeners: Set<() => void>;
  asking: Promise<void> | null;
  /** Counts the answers taken from saves: a read sent before one is out of date. */
  changes: number;
}

/**
 * One store per client: Settings › Modes and the Autotrack rows read the same answer, so a value
 * saved on Modes shows on the Autotrack card at once.
 */
const stores = new WeakMap<ApiClient, Store>();

function storeOf(api: ApiClient): Store {
  let store = stores.get(api);
  if (!store) {
    store = {
      values: null,
      forbidden: false,
      failed: false,
      listeners: new Set(),
      asking: null,
      changes: 0,
    };
    stores.set(api, store);
  }
  return store;
}

function tell(store: Store) {
  for (const listener of store.listeners) listener();
}

function ask(api: ApiClient, store: Store): Promise<void> {
  if (store.asking) return store.asking;
  const sentAfter = store.changes;
  // Asked on the next turn, so a client that cannot ask fails as a refused read would, never inside a render's effect.
  store.asking = Promise.resolve()
    .then(() => Promise.all(MODE_IDS.map((id) => api.getModeSettings(id))))
    .then(
      (views) => {
        store.asking = null;
        if (store.changes !== sentAfter) return;
        store.values = Object.fromEntries(views.map((view) => [view.mode, view.values]));
        store.failed = false;
        tell(store);
      },
      (error: unknown) => {
        store.asking = null;
        if (error instanceof ApiError && error.status === 403) store.forbidden = true;
        else if (store.values === null) store.failed = true;
        tell(store);
      },
    );
  return store.asking;
}

export interface ModeValuesState {
  /** Each mode's own values; null until read, and for a reader who may not read them. */
  values: ModeValues | null;
  /** The first read failed (not a refusal: that is no values). */
  failed: boolean;
  /** Asks again now. */
  refresh: () => void;
  /** Takes a mode's values as the server saved them. */
  apply: (view: ModeSettingsView) => void;
}

/**
 * The modes' own values (`GET settings/modes/{id}`, admins), shared by every reader on the page.
 * Read when a reader mounts; a save on Settings › Modes is taken at once. A reader who is not an
 * admin is refused, and gets no values: the line that shows them is not drawn.
 */
export function useModeValues(): ModeValuesState {
  const api = useApi();
  const subscribe = useCallback(
    (listener: () => void) => {
      const store = storeOf(api);
      store.listeners.add(listener);
      return () => {
        store.listeners.delete(listener);
      };
    },
    [api],
  );
  const values = useSyncExternalStore(subscribe, () => storeOf(api).values);
  const failed = useSyncExternalStore(subscribe, () => storeOf(api).failed);

  useEffect(() => {
    const store = storeOf(api);
    if (!store.forbidden) void ask(api, store);
  }, [api]);

  return useMemo(
    () => ({
      values,
      failed,
      refresh: () => {
        const store = storeOf(api);
        store.failed = false;
        tell(store);
        void ask(api, store);
      },
      apply: (view: ModeSettingsView) => {
        const store = storeOf(api);
        store.changes += 1;
        store.values = { ...store.values, [view.mode]: view.values };
        store.failed = false;
        tell(store);
      },
    }),
    [api, values, failed],
  );
}
