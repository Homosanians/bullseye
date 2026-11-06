import { useCallback, useMemo, useState } from 'react';
import type { FeedFilter, FeedShow, FeedView } from '../api/types';
import { type FeedChoice, showOf, useFeedChoice, viewIdOf } from './feedChoice';
import type { FeedTime } from './feedRows';
import { type FeedViews, useFeedViews } from './useFeedViews';

export interface FeedState {
  choice: FeedChoice;
  /** What the server is asked for: a view lists detections. */
  show: FeedShow;
  /** The filter set now: a view's own until it is changed. */
  filter: FeedFilter;
  setFilter: (filter: FeedFilter) => void;
  /** The time the list keeps to (the sheet's Time): never a view's, which store no time. */
  time: FeedTime;
  setTime: (time: FeedTime) => void;
  choose: (choice: FeedChoice) => void;
  /** The view chosen, or null. */
  view: FeedView | null;
  /** The view's filter has been changed and not saved. */
  changed: boolean;
  views: FeedViews;
}

const NO_FILTER: FeedFilter = {};

/**
 * What a feed shows and under which filter, shared by the list and the timeline's
 * marks, which follow it. The choice is remembered per user; the filter is the one set now, and
 * goes when another choice is made, except that a view brings its own.
 */
export function useFeedState(
  enabled: boolean,
  /**
   * The list an address names (the Events page's `?show=` or `?view=`): shown in place of the one
   * remembered, which stays as it was; only a list the user picks (`choose`) is remembered.
   */
  shown: FeedChoice | null = null,
): FeedState {
  const [remembered, setChoice] = useFeedChoice();
  const choice = shown ?? remembered;
  const views = useFeedViews(enabled);
  const viewId = viewIdOf(choice);
  const view = viewId === null ? null : (views.views.find((one) => one.id === viewId) ?? null);
  // A view that is gone (deleted elsewhere) is Alerts again, once the views are read.
  const gone = viewId !== null && view === null && views.loaded;
  const shownChoice: FeedChoice = gone ? 'alerts' : choice;
  const [held, setHeld] = useState<{
    choice: FeedChoice;
    filter: FeedFilter | null;
    time: FeedTime;
  }>({ choice, filter: null, time: 'any' });
  const own = held.choice === shownChoice ? held.filter : null;
  const time = held.choice === shownChoice ? held.time : 'any';
  const filter = own ?? view?.filter ?? NO_FILTER;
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
  const changed =
    view !== null && own !== null && JSON.stringify(own) !== JSON.stringify(view.filter);
  return useMemo(
    () => ({
      choice: shownChoice,
      show: showOf(shownChoice),
      filter,
      setFilter,
      time,
      setTime,
      choose,
      view,
      changed,
      views,
    }),
    [shownChoice, filter, setFilter, time, setTime, choose, view, changed, views],
  );
}
