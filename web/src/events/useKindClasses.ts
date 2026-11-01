import { useCallback, useContext, useEffect, useSyncExternalStore } from 'react';
import type { ApiClient } from '../api/client';
import { useApi } from '../api/context';
import { MeContext } from '../api/permissions';
import type { EventClass, EventKind } from '../api/types';
import { classOf, classesOf } from './eventWords';
import { isDrawnSource } from './eventKinds';

/*
 * The kinds the server holds, with their class (`events/kinds`), asked once per page and shared by
 * Search, Logs and every timeline on it. A kind that turns up without a class (one the socket or a
 * result just brought) asks the server again, once, a moment later, so a new vendor topic is
 * grouped and drawn without a reload. Until then it takes the fallback: a camera's own vendor
 * topic counts as status, so it draws no mark, and every kind this app names is an alarm.
 */

/** How long after an unknown kind turns up the kinds are asked again: several arrive together. */
export const KINDS_REFETCH_MS = 1000;

export interface KindsState {
  kinds: readonly EventKind[];
  classes: ReadonlyMap<string, EventClass>;
  /** The first answer came (or failed). */
  settled: boolean;
  failed: boolean;
}

const EMPTY: KindsState = { kinds: [], classes: new Map(), settled: false, failed: false };

class KindStore {
  state: KindsState = EMPTY;
  private readonly listeners = new Set<() => void>();
  private asking = false;
  private asked = false;
  private again = false;
  /** Kinds already asked about once: one that stays unknown is not asked about again. */
  private readonly noted = new Set<string>();
  private timer: ReturnType<typeof setTimeout> | null = null;

  constructor(private readonly api: ApiClient) {}

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  snapshot = () => this.state;

  ensure() {
    if (!this.asked) this.ask();
  }

  /** A kind was met: when the server has not classed it, ask again shortly, once for that kind. */
  note(source: string, kind: string) {
    const key = `${source}.${kind}`;
    if (!this.state.settled || this.state.classes.has(key) || this.noted.has(key)) return;
    this.noted.add(key);
    if (this.timer !== null) return;
    this.timer = setTimeout(() => {
      this.timer = null;
      this.ask();
    }, KINDS_REFETCH_MS);
  }

  private ask() {
    if (this.asking) {
      // Asked while an answer is on its way: ask once more when it lands, so nothing noted is lost.
      this.again = true;
      return;
    }
    this.asked = true;
    this.asking = true;
    const settle = () => {
      this.asking = false;
      if (this.again) {
        this.again = false;
        this.ask();
      }
    };
    this.api.listEventKinds().then(
      (kinds) => {
        this.set({ kinds, classes: classesOf(kinds), settled: true, failed: false });
        settle();
      },
      () => {
        // Asked again by the next screen that needs the kinds.
        this.asked = false;
        this.set({ ...this.state, settled: true, failed: true });
        settle();
      },
    );
  }

  private set(state: KindsState) {
    this.state = state;
    for (const listener of this.listeners) listener();
  }
}

/**
 * One store per client and signed-in user: `events/kinds` is filtered for the user on the server,
 * so another user signing in on the same page (sign-out and sign-in reload nothing) starts afresh
 * and never sees the kinds of the one before.
 */
const stores = new WeakMap<ApiClient, Map<string, KindStore>>();

function storeOf(api: ApiClient, user: string): KindStore {
  let byUser = stores.get(api);
  if (byUser === undefined) {
    byUser = new Map();
    stores.set(api, byUser);
  }
  let store = byUser.get(user);
  if (store === undefined) {
    // Only the current user's store is kept.
    byUser.clear();
    store = new KindStore(api);
    byUser.set(user, store);
  }
  return store;
}

export interface EventKinds extends KindsState {
  /** Say that a kind was met; an unclassed one makes the kinds be asked again (debounced, once). */
  note: (source: string, kind: string) => void;
}

/** The kinds and their classes, asked while `enabled` (a timeline that draws no marks asks nothing). */
export function useEventKinds(enabled = true): EventKinds {
  const me = useContext(MeContext);
  const store = storeOf(useApi(), me?.id ?? '');
  const state = useSyncExternalStore(store.subscribe, store.snapshot);
  useEffect(() => {
    if (enabled) store.ensure();
  }, [store, enabled]);
  const note = useCallback(
    (source: string, kind: string) => {
      store.note(source, kind);
    },
    [store],
  );
  return { ...state, note };
}

/** True for a detection the timeline draws as a mark and the Detections list shows: a camera's alarm, or a detection of Bullseye's detector. Status reports, the server's own events and Bullseye's plain motion never draw. */
export function drawsMark(
  classes: ReadonlyMap<string, EventClass>,
  event: { source: string; kind: string },
): boolean {
  return isDrawnSource(event.source) && classOf(classes, event.source, event.kind) === 'alarm';
}
