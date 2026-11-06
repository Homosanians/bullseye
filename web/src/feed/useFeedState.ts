import { useCallback, useMemo, useState } from 'react';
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
import type { FeedTime } from './feedRows';

export interface FeedState {
  choice: FeedChoice;
  /** What the server is asked for: a saved filter is every event under it. */
  show: FeedShow;
  /**
   * The filter set now over the list: the sheet's conditions, with the saved filter's id
   * (`saved`) when one is chosen, so that every reading (the list, the timeline's marks) passes it.
   */
  filter: FeedFilter;
  setFilter: (filter: FeedFilter) => void;
  /** The time the list keeps to (the sheet's Time). */
  time: FeedTime;
  setTime: (time: FeedTime) => void;
  choose: (choice: FeedChoice) => void;
  /** The saved filter chosen, or null for All events and Detections (and until it is read). */
  saved: SavedFilter | null;
  /** The saved filters and my places, shared with every picker. */
  filters: Filters;
}

const NO_FILTER: FeedFilter = {};

/**
 * What a feed shows and under which filter, shared by the list and the timeline's
 * marks, which follow it. The choice is remembered per user; the sheet's filter is the one set now,
 * and goes when another choice is made.
 */
export function useFeedState(
  enabled: boolean,
  /**
   * The list an address names (the Events page's `?show=` or `?filter=`): shown in place of the
   * one remembered, which stays as it was; only a list the user picks (`choose`) is remembered.
   */
  shown: FeedChoice | null = null,
): FeedState {
  const [remembered, setChoice] = useFeedChoice();
  const choice = currentChoice(shown ?? remembered);
  const filters = useFilters(enabled);
  const savedId = filterIdOf(choice);
  const saved = savedId === null ? null : filters.find(savedId);
  // A filter that is gone (deleted elsewhere, or no longer mine to use) is Detections again, once
  // the filters are read. While they cannot be read the choice stands: the server says.
  const gone = savedId !== null && saved === null && filters.loaded && !filters.failed;
  const shownChoice: FeedChoice = gone ? DEFAULT_CHOICE : choice;
  const shownId = gone ? null : savedId;
  const [held, setHeld] = useState<{
    choice: FeedChoice;
    filter: FeedFilter | null;
    time: FeedTime;
  }>({ choice, filter: null, time: 'any' });
  const own = (held.choice === shownChoice ? held.filter : null) ?? NO_FILTER;
  const time = held.choice === shownChoice ? held.time : 'any';
  const ownJson = JSON.stringify(own);
  const filter = useMemo<FeedFilter>(() => {
    const sheet = JSON.parse(ownJson) as FeedFilter;
    delete sheet.saved;
    return shownId === null ? sheet : { ...sheet, saved: shownId };
  }, [ownJson, shownId]);
  const choose = useCallback(
    (next: FeedChoice) => {
      setChoice(next);
      setHeld({ choice: next, filter: null, time: 'any' });
    },
    [setChoice],
  );
  const setFilter = useCallback(
    (next: FeedFilter) => {
      setHeld((was) => ({
        choice: shownChoice,
        filter: next,
        time: was.choice === shownChoice ? was.time : 'any',
      }));
    },
    [shownChoice],
  );
  const setTime = useCallback(
    (next: FeedTime) => {
      setHeld((was) =>
        was.choice === shownChoice
          ? { ...was, time: next }
          : { choice: shownChoice, filter: null, time: next },
      );
    },
    [shownChoice],
  );
  return useMemo(
    () => ({
      choice: shownChoice,
      show: showOf(shownChoice),
      filter,
      setFilter,
      time,
      setTime,
      choose,
      saved,
      filters,
    }),
    [shownChoice, filter, setFilter, time, setTime, choose, saved, filters],
  );
}
