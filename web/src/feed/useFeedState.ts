import { useMemo } from 'react';
import type { FeedFilter, FeedShow, SavedFilter } from '../api/types';
import { type Filters, useFilters } from '../filters/useFilters';
import {
  type FeedChoice,
  DEFAULT_CHOICE,
  currentChoice,
  filterIdOf,
  showOf,
  useFeedChoice,
} from './feedChoice';

export interface FeedState {
  choice: FeedChoice;
  /** What the server is asked for: a saved filter is every event under it. */
  show: FeedShow;
  /**
   * The filter over the list: the saved filter's id (`saved`) when one is chosen, so that every
   * reading (the list, the timeline's marks) passes it; nothing for All events and Detections.
   */
  filter: FeedFilter;
  choose: (choice: FeedChoice) => void;
  /** The saved filter chosen, or null for All events and Detections (and until it is read). */
  saved: SavedFilter | null;
  /** The saved filters and my places, shared with every picker. */
  filters: Filters;
}

/**
 * What a feed shows (one Filter), shared by the list and the timeline's marks, which
 * follow it: All events, Detections or one saved filter, nothing more. The choice is remembered
 * per user.
 */
export function useFeedState(
  enabled: boolean,
  /**
   * The list an address names (the Events page's `?show=` or `?filter=`): shown in place of the
   * one remembered, which stays as it was; only a list the user picks (`choose`) is remembered.
   */
  shown: FeedChoice | null = null,
): FeedState {
  const [remembered, choose] = useFeedChoice();
  const choice = currentChoice(shown ?? remembered);
  const filters = useFilters(enabled);
  const savedId = filterIdOf(choice);
  const saved = savedId === null ? null : filters.find(savedId);
  // A filter that is gone (deleted elsewhere, or no longer mine to use) is Detections again, once
  // the filters are read. While they cannot be read the choice stands: the server says.
  const gone = savedId !== null && saved === null && filters.loaded && !filters.failed;
  const shownChoice: FeedChoice = gone ? DEFAULT_CHOICE : choice;
  const shownId = gone ? null : savedId;
  const filter = useMemo<FeedFilter>(() => (shownId === null ? {} : { saved: shownId }), [shownId]);
  return useMemo(
    () => ({ choice: shownChoice, show: showOf(shownChoice), filter, choose, saved, filters }),
    [shownChoice, filter, choose, saved, filters],
  );
}
