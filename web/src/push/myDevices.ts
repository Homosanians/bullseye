import { useCallback, useContext, useMemo, useSyncExternalStore } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { usePermissions } from '../api/permissions';
import type { PushDevice } from '../api/types';

/*
 * The devices that get my notices by push (`GET notifications/push/subscriptions`), read once for
 * everything on screen that asks: Preferences, which changes them, and every place with Notify me,
 * which says when there is none. What Preferences changes is at once what the others say. Read again
 * when a screen asks after none did, as a device may be set up or removed elsewhere meanwhile.
 */

export interface MyDevices {
  /** Null until they are read, and when they could not be: never taken for none. */
  devices: readonly PushDevice[] | null;
  /** Why the last read failed; null otherwise. */
  failure: { error: unknown } | null;
}

interface Store {
  value: MyDevices;
  listeners: Set<() => void>;
  reading: boolean;
  /** Changed or asked again during a read: its answer may be older, so it is read once more. */
  again: boolean;
}

const UNREAD: MyDevices = { devices: null, failure: null };

/** By client, then by user: another person signed in has devices of their own. */
const stores = new WeakMap<ApiClient, Map<string, Store>>();

function storeOf(api: ApiClient, user: string): Store {
  const ofApi = stores.get(api) ?? new Map<string, Store>();
  stores.set(api, ofApi);
  const store = ofApi.get(user) ?? {
    value: UNREAD,
    listeners: new Set<() => void>(),
    reading: false,
    again: false,
  };
  ofApi.set(user, store);
  return store;
}

function put(store: Store, value: MyDevices) {
  store.value = value;
  for (const listener of store.listeners) listener();
}

function read(api: ApiClient, store: Store) {
  if (store.reading) {
    store.again = true;
    return;
  }
  store.reading = true;
  const settle = (value: MyDevices) => {
    store.reading = false;
    if (!store.again) {
      put(store, value);
      return;
    }
    store.again = false;
    read(api, store);
  };
  api.listPushDevices().then(
    (devices) => {
      settle({ devices, failure: null });
    },
    (error: unknown) => {
      // A list read before stands: only one never read has nothing to show.
      const { devices } = store.value;
      settle({ devices, failure: devices === null ? { error } : null });
    },
  );
}

const nothing = () => undefined;

/**
 * My devices, and the ways Preferences keeps them: `change` after a write took (a list not known is
 * read instead), `reload` after something the server may have changed.
 */
export function useMyDevices(): MyDevices & {
  change: (next: (devices: readonly PushDevice[]) => readonly PushDevice[]) => void;
  reload: () => void;
} {
  const api = useContext(ApiContext);
  const user = usePermissions().me?.id ?? '';
  const store = useMemo(() => (api === null ? null : storeOf(api, user)), [api, user]);
  const subscribe = useCallback(
    (onChange: () => void) => {
      if (api === null || store === null) return nothing;
      store.listeners.add(onChange);
      if (store.listeners.size === 1 && !store.reading) read(api, store);
      return () => {
        store.listeners.delete(onChange);
      };
    },
    [api, store],
  );
  const value = useSyncExternalStore(subscribe, () => store?.value ?? UNREAD);
  const reload = useCallback(() => {
    if (api !== null && store !== null) read(api, store);
  }, [api, store]);
  const change = useCallback(
    (next: (devices: readonly PushDevice[]) => readonly PushDevice[]) => {
      if (api === null || store === null) return;
      const known = store.value.devices;
      if (known === null || store.reading) read(api, store);
      if (known !== null) put(store, { devices: next(known), failure: null });
    },
    [api, store],
  );
  return { ...value, change, reload };
}
