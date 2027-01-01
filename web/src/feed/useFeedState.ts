import { useMemo } from 'react';
import type { FeedFilter, FeedShow, SavedFilter } from '../api/types';
import { filterIncludesCamera } from '../filters/cameraScope';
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
  /** The saved filter chosen is no longer there for me: the list is Detections in its place. */
  gone: boolean;
  /** The saved filters and my places, shared with every picker. */
  filters: Filters;
  /** The one camera of a one-camera feed: its picker lists only the filters that include it. */
  cameraId: string | null;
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
  /**
   * The one camera of a one-camera feed, or null for the grid's. A saved
   * filter whose cameras leave it out is shown as Detections here, and the choice remembered
   * stays as it was: the grid's feed still shows it.
   */
  cameraId: string | null = null,
): FeedState {
  const [remembered, choose] = useFeedChoice();
  const choice = currentChoice(shown ?? remembered);
  const filters = useFilters(enabled);
  const savedId = filterIdOf(choice);
  const found = savedId === null ? null : filters.find(savedId);
  // A filter that is gone (deleted elsewhere, or no longer mine to use) is Detections again, once
  // the filters are read. While they cannot be read the choice stands: the server says.
  const gone = savedId !== null && found === null && filters.loaded && !filters.failed;
  const elsewhere = found !== null && cameraId !== null && !filterIncludesCamera(found, cameraId);
  const fallsBack = gone || elsewhere;
  const shownChoice: FeedChoice = fallsBack ? DEFAULT_CHOICE : choice;
  const shownId = fallsBack ? null : savedId;
  const saved = elsewhere ? null : found;
  const filter = useMemo<FeedFilter>(() => (shownId === null ? {} : { saved: shownId }), [shownId]);
  return useMemo(
    () => ({
      choice: shownChoice,
      show: showOf(shownChoice),
      filter,
      choose,
      saved,
      gone,
      filters,
      cameraId,
    }),
    [shownChoice, filter, choose, saved, gone, filters, cameraId],
  );
}
