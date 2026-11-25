import { useMemo } from 'react';
import type { BoxEventModel } from '../api/types';
import type { CameraNaming } from '../screens/timeline/cameraNaming';
import type { ZoneClock } from '../screens/zoneClock';
import { filterIdOf, type FeedChoice } from './feedChoice';
import { rowEvent } from './feedRows';
import { FeedList, type ListDay } from './FeedList';
import { FeedPicker } from './FeedPicker';
import { useFeed } from './useFeed';
import type { FeedState } from './useFeedState';
import styles from './feed.module.css';

export interface FeedPanelProps {
  state: FeedState;
  /** The cameras listed: the one camera of its panel, or the grid's. */
  cameraIds: readonly string[];
  cameraName: CameraNaming;
  /** The one camera's name, for the empty list's line; absent on the grid. */
  emptyCamera?: string;
  clock: ZoneClock;
  leadInMs: number;
  onPlay: (timeMs: number, event: BoxEventModel) => void;
  now: number;
  day: ListDay | null;
  enabled: boolean;
  /** On a phone: the picker is chips. */
  chips?: boolean;
  /** The kinds the timeline's event filter shows: the list keeps to them. */
  shows?: (event: Pick<BoxEventModel, 'source' | 'kind'>) => boolean;
}

/**
 * The empty list's one line, naming what is empty: the saved filter chosen, else the camera
 * ("Nothing from Dune yet"). The feed reads any time, so no time is named.
 */
export function feedEmptyWords(
  choice: FeedChoice,
  savedName: string | null,
  camera: string | undefined,
): string {
  if (filterIdOf(choice) !== null) return `Nothing from ${savedName ?? 'this filter'} yet`;
  if (choice === 'detections')
    return camera === undefined ? 'No detections yet' : `No detections from ${camera} yet`;
  return camera === undefined ? 'No events from these cameras yet' : `Nothing from ${camera} yet`;
}

/**
 * The Feed tab beside the timeline (one Filter): the picker of saved filters, in the
 * one grouping every filter list shares, and the list under the filter chosen. No refinement of
 * its own: a filter is changed on the Events page, where it is kept.
 */
export function FeedPanel({
  state,
  cameraIds,
  cameraName,
  emptyCamera,
  clock,
  leadInMs,
  onPlay,
  now,
  day,
  enabled,
  chips = false,
  shows,
}: FeedPanelProps) {
  // On the day played, the list reads up to its end: that day heads it at once.
  const feed = useFeed(
    state.show,
    state.filter,
    cameraIds,
    enabled,
    'any',
    clock,
    day === null ? null : day.toMs,
  );
  // The list keeps to the kinds the timeline's event filter shows.
  const shownRows = useMemo(
    () => (shows === undefined ? feed.rows : feed.rows.filter((row) => shows(rowEvent(row)))),
    [feed.rows, shows],
  );

  return (
    <div className={styles.feedPanel} data-testid="feed-panel">
      <div className={styles.feedBar}>
        <FeedPicker
          choice={state.choice}
          onChoose={state.choose}
          lists={state.filters.lists}
          chips={chips}
          cameraId={state.cameraId}
        />
      </div>
      <FeedList
        show={state.show}
        rows={shownRows}
        cameraName={cameraName}
        clock={clock}
        leadInMs={leadInMs}
        onPlay={(timeMs, row) => {
          onPlay(timeMs, rowEvent(row));
        }}
        loading={feed.loading}
        done={feed.done}
        failed={feed.failed}
        error={feed.error}
        onMore={feed.more}
        {...(feed.newer === null ? {} : { onNewer: feed.newer })}
        newerLoading={feed.newerLoading}
        keepPlace={day !== null}
        now={now}
        day={day}
        emptyWords={feedEmptyWords(state.choice, state.saved?.name ?? null, emptyCamera)}
        {...(state.choice === 'all'
          ? {}
          : {
              onShowAll: () => {
                state.choose('all');
              },
            })}
      />
    </div>
  );
}
