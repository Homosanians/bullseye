import { useCallback, useEffect, useState } from 'react';
import { useApi } from '../api/context';
import type { FeedFilter, FeedView } from '../api/types';

export interface FeedViews {
  /** The user's own views, in their order; empty before the first reading. */
  views: readonly FeedView[];
  /** The views have been read (or could not be): a view not among them is gone. */
  loaded: boolean;
  /** Saves the filter as a new view; the view as kept. Throws the server's refusal (a name taken, a 21st). */
  save: (name: string, filter: FeedFilter) => Promise<FeedView>;
  rename: (view: FeedView, name: string) => Promise<FeedView>;
  /** Keeps the view's name and puts the filter in it. */
  update: (view: FeedView, filter: FeedFilter) => Promise<FeedView>;
  remove: (view: FeedView) => Promise<void>;
}

/** The user's views of the feed: personal saved filters, read once and kept in step with each change. */
export function useFeedViews(enabled: boolean): FeedViews {
  const api = useApi();
  const [views, setViews] = useState<readonly FeedView[]>([]);
  const [loaded, setLoaded] = useState(false);

  useEffect(() => {
    if (!enabled) return;
    let live = true;
    api.listFeedViews().then(
      (list) => {
        if (live) {
          setViews(list);
          setLoaded(true);
        }
      },
      () => {
        // No views: the picker offers Alerts, Detections and All events.
        if (live) setLoaded(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, enabled]);

  const save = useCallback(
    async (name: string, filter: FeedFilter) => {
      const view = await api.createFeedView({ name, filter });
      setViews((list) => [...list, view]);
      return view;
    },
    [api],
  );
  const put = useCallback(
    async (view: FeedView, name: string, filter: FeedFilter) => {
      const kept = await api.updateFeedView(view.id, { name, filter });
      setViews((list) => list.map((one) => (one.id === kept.id ? kept : one)));
      return kept;
    },
    [api],
  );
  const rename = useCallback((view: FeedView, name: string) => put(view, name, view.filter), [put]);
  const update = useCallback(
    (view: FeedView, filter: FeedFilter) => put(view, view.name, filter),
    [put],
  );
  const remove = useCallback(
    async (view: FeedView) => {
      await api.deleteFeedView(view.id);
      setViews((list) => list.filter((one) => one.id !== view.id));
    },
    [api],
  );
  return { views, loaded, save, rename, update, remove };
}
