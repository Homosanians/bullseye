import { useCallback, useMemo, useState } from 'react';
import type { FeedFilter, FeedShow, FeedView } from '../api/types';
import { type FeedChoice, showOf, useFeedChoice, viewIdOf } from './feedChoice';
import { type FeedViews, useFeedViews } from './useFeedViews';

export interface FeedState {
  choice: FeedChoice;
  /** What the server is asked for: a view lists detections. */
  show: FeedShow;
  /** The filter set now: a view's own until it is changed. */
  filter: FeedFilter;
  setFilter: (filter: FeedFilter) => void;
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
export function useFeedState(enabled: boolean): FeedState {
  const [choice, setChoice] = useFeedChoice();
  const views = useFeedViews(enabled);
  const viewId = viewIdOf(choice);
  const view = viewId === null ? null : (views.views.find((one) => one.id === viewId) ?? null);
  // A view that is gone (deleted elsewhere) is Alerts again, once the views are read.
  const gone = viewId !== null && view === null && views.views.length > 0;
  const shownChoice: FeedChoice = gone ? 'alerts' : choice;
  const [held, setHeld] = useState<{ choice: FeedChoice; filter: FeedFilter | null }>({
    choice,
    filter: null,
  });
  const own = held.choice === shownChoice ? held.filter : null;
  const filter = own ?? view?.filter ?? NO_FILTER;
  const choose = useCallback(
    (next: FeedChoice) => {
      setChoice(next);
      setHeld({ choice: next, filter: null });
    },
    [setChoice],
  );
  const setFilter = useCallback(
    (next: FeedFilter) => {
      setHeld({ choice: shownChoice, filter: next });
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
      choose,
      view,
      changed,
      views,
    }),
    [shownChoice, filter, setFilter, choose, view, changed, views],
  );
}
