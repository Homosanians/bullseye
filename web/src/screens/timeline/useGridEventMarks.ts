import { useMemo } from 'react';
import type { FeedFilter, FeedShow } from '../../api/types';
import { useFeedMarks } from '../../feed/useFeedMarks';
import type { EventMarks } from './useEventMarks';

const NO_FILTER: FeedFilter = {};

/**
 * The marks of the grid's timeline (the multi-tile scroller): the Alerts of the grid's cameras by
 * default (a match of an alert rule, read from the Alerts feed, no longer the
 * cameras' counted types), or their Detections or All events as View options choose.
 * `cameraIds` are the cameras whose marks are shown (View options may leave some out). At most
 * `MARK_CAP` of them, for the view and a span either side.
 */
export function useGridEventMarks(
  cameraIds: readonly string[],
  enabled: boolean,
  fromMs: number,
  toMs: number,
  show: FeedShow = 'detections',
  /** A saved filter's id: the marks pass it too. */
  saved: string | null = null,
): EventMarks {
  const filter = useMemo(() => (saved === null ? NO_FILTER : { saved }), [saved]);
  return useFeedMarks(show, filter, cameraIds, enabled, fromMs, toMs);
}
