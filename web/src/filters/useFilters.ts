import { useCallback, useContext, useEffect, useMemo, useSyncExternalStore } from 'react';
import type { ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import {
  FILTER_ALL_EVENTS_ID,
  FILTER_DETECTIONS_ID,
  FILTER_SYSTEM_PREFIX,
  type FilterListGroup,
  type FilterPlace,
  type SavedFilter,
} from '../api/types';
import { MODULES_CHANGED } from '../modules/useModules';
import { CORE_GROUPS } from './filterGroups';

/*
 * The saved filters, read once per client and shared by every screen that lists them:
 * the Events page's left column, Live's Feed tab and the timeline's pickers (one Filter everywhere).
 * A write anywhere reads the list again, so each of them shows the same names in the same order.
 */

export interface FiltersSnapshot {
  /** Read (or could not be): a filter not among them is gone. */
  loaded: boolean;
  /** The list could not be read: All events and Detections are offered alone. */
  failed: boolean;
  /** Mine, as the server orders them (placed first in my order, then the rest, system filters last). */
  filters: readonly SavedFilter[];
  /** An admin's: other users' private filters, listed apart and read-only. */
  others: readonly SavedFilter[];
  /** My places (order, pin, hide). */
  places: readonly FilterPlace[];
  /** The groups every list draws its filters under, as the box orders them (its core four until read). */
  groups?: readonly FilterListGroup[];
}

const EMPTY: FiltersSnapshot = {
  loaded: false,
  failed: false,
  filters: [],
  others: [],
  places: [],
  groups: CORE_GROUPS,
};

interface Store {
  snapshot: FiltersSnapshot;
  listeners: Set<() => void>;
  /** The reading in flight, so that screens opening together ask once. */
  reading: Promise<void> | null;
  /** Bumped by each reading and each write of places: an older answer that lands late is dropped. */
  ticket: number;
  /** The places write in flight: the next waits for it. */
  writing: Promise<void>;
  /** Reads the list again when a module was switched: listened for while anyone shows the list. */
  reread: () => void;
}

const stores = new WeakMap<ApiClient, Store>();
/** No client above (a part shown alone): All events and Detections, never read. */
const NO_CLIENT: Store = {
  snapshot: { ...EMPTY, loaded: true, failed: true },
  listeners: new Set(),
  reading: null,
  ticket: 0,
  writing: Promise.resolve(),
  reread: () => undefined,
};

function storeOf(api: ApiClient | null): Store {
  if (api === null) return NO_CLIENT;
  let store = stores.get(api);
  if (!store) {
    const created: Store = {
      snapshot: EMPTY,
      listeners: new Set(),
      reading: null,
      ticket: 0,
      writing: Promise.resolve(),
      // A module's filters are listed only while the module is on.
      reread: () => {
        if (created.snapshot.loaded) void readFilters(api);
      },
    };
    store = created;
    stores.set(api, store);
  }
  return store;
}

function listen(store: Store, listener: () => void) {
  store.listeners.add(listener);
  if (store.listeners.size === 1) window.addEventListener(MODULES_CHANGED, store.reread);
  return () => {
    store.listeners.delete(listener);
    if (store.listeners.size === 0) window.removeEventListener(MODULES_CHANGED, store.reread);
  };
}

function publish(store: Store, snapshot: FiltersSnapshot) {
  store.snapshot = snapshot;
  for (const listener of store.listeners) listener();
}

/** Reads the list and my places again; every screen listing them follows. */
export function readFilters(api: ApiClient): Promise<void> {
  const store = storeOf(api);
  const ticket = ++store.ticket;
  const reading = Promise.all([api.listFilters(), api.getFilterPlaces().catch(() => null)]).then(
    ([list, places]) => {
      if (ticket !== store.ticket) return;
      publish(store, {
        loaded: true,
        failed: false,
        filters: list.filters,
        others: list.others ?? [],
        places: places ?? store.snapshot.places,
        groups: list.groups !== undefined && list.groups.length > 0 ? list.groups : CORE_GROUPS,
      });
    },
    () => {
      if (ticket !== store.ticket) return;
      publish(store, { ...store.snapshot, loaded: true, failed: true });
    },
  );
  store.reading = reading;
  void reading.finally(() => {
    if (store.reading === reading) store.reading = null;
  });
  return reading;
}

/**
 * Writes my places: shown at once, a reading in flight dropped (its places are older), and one
 * write at a time in the order asked, so two quick moves never land out of order.
 */
function writePlaces(
  api: ApiClient,
  store: Store,
  places: readonly { filterId: string; pinned: boolean; hidden: boolean }[],
): Promise<void> {
  store.ticket++;
  publish(store, {
    ...store.snapshot,
    places: places.map((one, position) => ({ ...one, position })),
  });
  const write = store.writing.then(async () => {
    const ticket = ++store.ticket;
    const kept = await api.putFilterPlaces({ places: places.map((one) => ({ ...one })) });
    if (ticket === store.ticket) publish(store, { ...store.snapshot, places: kept });
  });
  store.writing = write.catch(() => undefined);
  return write;
}

/** Forgets what was read (a test's fresh start, a user signing out). */
export function forgetFilters(api: ApiClient): void {
  stores.delete(api);
}

export const isBuiltInList = (filter: Pick<SavedFilter, 'builtIn'>) =>
  filter.builtIn === 'all_events' || filter.builtIn === 'detections';
export const isSystemFilter = (filter: Pick<SavedFilter, 'builtIn'>) =>
  filter.builtIn?.startsWith(FILTER_SYSTEM_PREFIX) === true;

/** All events and Detections as the box names them, or as this release does when they cannot be read. */
const FALLBACK_BUILT_INS: readonly SavedFilter[] = [
  fallback(FILTER_ALL_EVENTS_ID, 'All events', 'all_events'),
  fallback(FILTER_DETECTIONS_ID, 'Detections', 'detections'),
];

function fallback(id: string, name: string, builtIn: string): SavedFilter {
  return {
    id,
    name,
    visibility: 'public',
    builtIn,
    ownerUserId: null,
    createdBy: null,
    conditions: null,
    revision: 1,
    created: '',
    updated: '',
    hiddenCameras: 0,
  };
}

export interface FilterLists {
  /** All events and Detections (read, or this release's own until they are): never deleted. */
  builtIns: readonly SavedFilter[];
  /** The filters shown, built-ins included, public and private: pinned first, then in my order. */
  shown: readonly SavedFilter[];
  /** My filters I hid: kept out of the pickers, listed apart in the left column to be shown again. */
  hidden: readonly SavedFilter[];
  /** Shown and hidden together, in the one order (a hidden one chosen keeps its place in a picker). */
  ordered: readonly SavedFilter[];
  /** The groups to draw them under (`filterSections`). */
  groups: readonly FilterListGroup[];
  /** The system filters (camera offline and the rest): My subscriptions only. */
  system: readonly SavedFilter[];
  /** An admin's: others' private filters. */
  others: readonly SavedFilter[];
}

/** The lists the screens show, from what was read. */
export function filterLists(snapshot: FiltersSnapshot): FilterLists {
  const read = snapshot.filters;
  const builtIns = (['all_events', 'detections'] as const).map(
    (key) =>
      read.find((filter) => filter.builtIn === key) ??
      (FALLBACK_BUILT_INS.find((filter) => filter.builtIn === key) as SavedFilter),
  );
  const place = new Map(snapshot.places.map((one) => [one.filterId, one]));
  // All events and Detections are placed like any filter (the owner's model: hidden and moved too);
  // until they are read, the release's own stand in.
  const listed = [...builtIns, ...read.filter((filter) => filter.builtIn === null)];
  const rank = (filter: SavedFilter) => {
    const at = place.get(filter.id);
    // Unplaced: the built-ins first, then the rest after the placed ones, in the server's order.
    const unplaced =
      filter.builtIn !== null ? -1e6 + builtIns.indexOf(filter) : 1e6 + listed.indexOf(filter);
    return (at?.pinned ? 0 : 1) * 1e9 + (at?.position ?? unplaced);
  };
  const ordered = [...listed].sort((a, b) => rank(a) - rank(b));
  return {
    builtIns,
    shown: ordered.filter((filter) => place.get(filter.id)?.hidden !== true),
    hidden: ordered.filter((filter) => place.get(filter.id)?.hidden === true),
    ordered,
    groups: snapshot.groups ?? CORE_GROUPS,
    system: read.filter(isSystemFilter),
    others: snapshot.others,
  };
}

export interface Filters extends FiltersSnapshot {
  lists: FilterLists;
  /** A filter of mine (or a built-in) by its id; null when it is not among them. */
  find: (id: string) => SavedFilter | null;
  reload: () => Promise<void>;
  /**
   * Writes my places: `order` is my filters' ids in the order wanted (built-ins first, as they
   * stay), each with its pin and hide. The whole list is sent, as the route replaces it.
   */
  place: (
    places: readonly { filterId: string; pinned: boolean; hidden: boolean }[],
  ) => Promise<void>;
}

/** The saved filters and my places, read once and shared (see the file's note). */
export function useFilters(enabled = true): Filters {
  const api = useContext(ApiContext);
  const store = storeOf(api);
  const subscribe = useCallback((listener: () => void) => listen(store, listener), [store]);
  const snapshot = useSyncExternalStore(subscribe, () => store.snapshot);
  useEffect(() => {
    if (!enabled || api === null) return;
    if (!store.snapshot.loaded && store.reading === null) void readFilters(api);
  }, [api, enabled, store]);
  const reload = useCallback(() => (api === null ? Promise.resolve() : readFilters(api)), [api]);
  const place = useCallback<Filters['place']>(
    async (places) => {
      if (api === null) return;
      const write = writePlaces(api, store, places);
      try {
        await write;
      } catch (failure) {
        await readFilters(api);
        throw failure;
      }
    },
    [api, store],
  );
  return useMemo(() => {
    const lists = filterLists(snapshot);
    const find = (id: string) =>
      lists.builtIns.find((filter) => filter.id === id) ??
      snapshot.filters.find((filter) => filter.id === id) ??
      null;
    return { ...snapshot, lists, find, reload, place };
  }, [snapshot, reload, place]);
}

/**
 * My places with one filter's changed (or moved by `move` places), every filter I list kept: the
 * list `place` sends. Built-ins keep their places first.
 */
export function placesWith(
  filters: Filters,
  filterId: string,
  change: { pinned?: boolean; hidden?: boolean; move?: -1 | 1 },
): { filterId: string; pinned: boolean; hidden: boolean }[] {
  const place = new Map(filters.places.map((one) => [one.filterId, one]));
  const order = [...filters.lists.shown, ...filters.lists.hidden].filter((filter) =>
    filters.filters.some((one) => one.id === filter.id),
  );
  const ids = order.map((filter) => filter.id);
  const at = ids.indexOf(filterId);
  if (change.move !== undefined && at >= 0) {
    // Moved among my shown filters only: past a built-in or into the hidden ones it does not go.
    const shown = filters.lists.shown.map((filter) => filter.id);
    const inShown = shown.indexOf(filterId);
    const to = shown[inShown + change.move];
    if (inShown >= 0 && to !== undefined) {
      const other = ids.indexOf(to);
      ids[at] = to;
      ids[other] = filterId;
    }
  }
  return ids.map((id) => ({
    filterId: id,
    pinned:
      id === filterId && change.pinned !== undefined
        ? change.pinned
        : (place.get(id)?.pinned ?? false),
    hidden:
      id === filterId && change.hidden !== undefined
        ? change.hidden
        : (place.get(id)?.hidden ?? false),
  }));
}

/** My places with my shown filters in the order given (a drag's drop): built-ins first, hidden last. */
export function placesInOrder(
  filters: Filters,
  shownIds: readonly string[],
): { filterId: string; pinned: boolean; hidden: boolean }[] {
  const place = new Map(filters.places.map((one) => [one.filterId, one]));
  const ids = [...shownIds, ...filters.lists.hidden.map((filter) => filter.id)].filter((id) =>
    filters.filters.some((one) => one.id === id),
  );
  return ids.map((id) => ({
    filterId: id,
    pinned: place.get(id)?.pinned ?? false,
    hidden: place.get(id)?.hidden ?? false,
  }));
}
