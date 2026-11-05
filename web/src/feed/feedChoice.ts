import { useCallback, useState } from 'react';
import { usePermissions } from '../api/permissions';
import type { FeedShow } from '../api/types';

/**
 * What the feed shows: Alerts (the default), Detections, All events, or one of the
 * user's views (`view:<id>`).
 */
export type FeedChoice = FeedShow | `view:${string}`;

export const FEED_CHOICES: readonly { value: FeedShow; label: string }[] = [
  { value: 'alerts', label: 'Alerts' },
  { value: 'detections', label: 'Detections' },
  { value: 'all', label: 'All events' },
];

export const viewChoice = (viewId: string): FeedChoice => `view:${viewId}`;

/** The view a choice names, or null for Alerts, Detections and All events. */
export function viewIdOf(choice: FeedChoice): string | null {
  return choice.startsWith('view:') ? choice.slice('view:'.length) : null;
}

/**
 * What the server is asked for: a view lists detections under its filter. A view is the owner's
 * "a list of detections except a few zones", so it never shows motion or system events.
 */
export function showOf(choice: FeedChoice): FeedShow {
  return viewIdOf(choice) === null ? (choice as FeedShow) : 'detections';
}

const KEY = 'bullseye.feedChoice';

function parse(value: string | null): FeedChoice {
  if (value === 'alerts' || value === 'detections' || value === 'all') return value;
  if (value !== null && value.startsWith('view:') && value.length > 'view:'.length) {
    return value as FeedChoice;
  }
  return 'alerts';
}

/** The choice this user made last on this browser; Alerts before any, or when storage refuses. */
export function readFeedChoice(userId: string | null): FeedChoice {
  try {
    return parse(window.localStorage.getItem(`${KEY}.${userId ?? ''}`));
  } catch {
    return 'alerts';
  }
}

export function rememberFeedChoice(userId: string | null, choice: FeedChoice): void {
  try {
    window.localStorage.setItem(`${KEY}.${userId ?? ''}`, choice);
  } catch {
    // Not remembered.
  }
}

/** The feed's choice, remembered per user (another user signed in on the browser has their own). */
export function useFeedChoice(): [FeedChoice, (choice: FeedChoice) => void] {
  const userId = usePermissions().me?.id ?? null;
  const [held, setHeld] = useState(() => ({ userId, choice: readFeedChoice(userId) }));
  const current = held.userId === userId ? held.choice : readFeedChoice(userId);
  if (held.userId !== userId) setHeld({ userId, choice: current });
  const choose = useCallback(
    (choice: FeedChoice) => {
      rememberFeedChoice(userId, choice);
      setHeld({ userId, choice });
    },
    [userId],
  );
  return [current, choose];
}
