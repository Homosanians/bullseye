import { useCallback, useSyncExternalStore } from 'react';
import { usePermissions } from '../api/permissions';
import type { FeedShow } from '../api/types';

/**
 * What the feed shows (one Filter everywhere): All events, Detections, or one of the
 * saved filters (`filter:<id>`), public or private. Alerts is no fixed list any more: today's alert
 * rules are public filters. `alerts` and `view:<id>` are read from older addresses and storage only.
 */
export type FeedChoice = FeedShow | `view:${string}` | `filter:${string}`;

/** The built-in lists, as the left column and the pickers name them before any filter is read. */
export const FEED_CHOICES: readonly { value: 'all' | 'detections'; label: string }[] = [
  { value: 'all', label: 'All events' },
  { value: 'detections', label: 'Detections' },
];

/** The list a choice starts as when none was made (Live with many cameras: Detections). */
export const DEFAULT_CHOICE: FeedChoice = 'detections';

export const filterChoice = (filterId: string): FeedChoice => `filter:${filterId}`;

/** The saved filter a choice names, or null for All events and Detections. */
export function filterIdOf(choice: FeedChoice): string | null {
  return choice.startsWith('filter:') ? choice.slice('filter:'.length) : null;
}

/**
 * A choice of an older release in today's words: a view is its owner's private filter now, with
 * the same id (the server's sync), and Alerts, no fixed list any more, is Detections.
 */
export function currentChoice(choice: FeedChoice): FeedChoice {
  if (choice.startsWith('view:')) return filterChoice(choice.slice('view:'.length));
  if (choice === 'alerts') return 'detections';
  return choice;
}

/**
 * What the server is asked for: a saved filter is every event under it (`feed?show=all&filter=`);
 * Detections and All events are the feed's own lists.
 */
export function showOf(choice: FeedChoice): FeedShow {
  const current = currentChoice(choice);
  return filterIdOf(current) === null ? (current as FeedShow) : 'all';
}

const KEY = 'bullseye.feedChoice';

function parse(value: string | null): FeedChoice {
  if (value === 'alerts' || value === 'detections' || value === 'all') return currentChoice(value);
  for (const prefix of ['view:', 'filter:']) {
    if (value?.startsWith(prefix) === true && value.length > prefix.length) {
      return currentChoice(value as FeedChoice);
    }
  }
  return DEFAULT_CHOICE;
}

/**
 * The choice as one value for the whole page (the Dune detection the
 * timeline hid). Every view that shows it (the feed beside Live, the one camera's timeline and its
 * marks, the Events page) reads this store, so a choice made in one is in every other at once,
 * without a remount; a choice made in another tab of this browser comes by the `storage` event.
 * The store holds no copy while storage answers: what is stored is the choice.
 */
const listeners = new Set<() => void>();
/** Choices storage refused to keep, by user: this page still shows them. */
const unstored = new Map<string, FeedChoice>();

function told(): void {
  for (const listener of listeners) listener();
}

function onStorage(event: StorageEvent): void {
  // A null key is storage cleared; else only this store's keys concern it.
  if (event.key === null || event.key.startsWith(`${KEY}.`)) told();
}

function subscribe(listener: () => void): () => void {
  if (listeners.size === 0) window.addEventListener('storage', onStorage);
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) window.removeEventListener('storage', onStorage);
  };
}

/** The choice this user made last on this browser; Detections before any, or when storage refuses. */
export function readFeedChoice(userId: string | null): FeedChoice {
  const user = userId ?? '';
  const held = unstored.get(user);
  if (held !== undefined) return held;
  try {
    return parse(window.localStorage.getItem(`${KEY}.${user}`));
  } catch {
    return DEFAULT_CHOICE;
  }
}

export function rememberFeedChoice(userId: string | null, choice: FeedChoice): void {
  const user = userId ?? '';
  try {
    window.localStorage.setItem(`${KEY}.${user}`, choice);
    unstored.delete(user);
  } catch {
    // Not remembered past this page, but every view of it shows the choice.
    unstored.set(user, choice);
  }
  told();
}

/**
 * The feed's choice, remembered per user (another user signed in on the browser has their own),
 * one value for every view that shows it. A one-camera view may show Detections in place of a
 * filter that leaves its camera out (`useFeedState`); the choice stays as made.
 */
export function useFeedChoice(): [FeedChoice, (choice: FeedChoice) => void] {
  const userId = usePermissions().me?.id ?? null;
  const read = useCallback(() => readFeedChoice(userId), [userId]);
  const current = useSyncExternalStore(subscribe, read, read);
  const choose = useCallback(
    (choice: FeedChoice) => {
      rememberFeedChoice(userId, choice);
    },
    [userId],
  );
  return [current, choose];
}
