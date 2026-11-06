import { SlidersHorizontal } from 'lucide-react';
import { useMemo, useState } from 'react';
import type { BoxEventModel } from '../api/types';
import { Button } from '../components/Button';
import { Icon } from '../components/Icon';
import type { CameraNaming } from '../screens/timeline/cameraNaming';
import type { ZoneClock } from '../screens/zoneClock';
import { conditionCount, rowEvent } from './feedRows';
import { FeedList, type ListDay } from './FeedList';
import { FeedPicker } from './FeedPicker';
import { FilterSheet, type SheetCamera } from './FilterSheet';
import { useAlertActions } from './useAlertActions';
import { useFeed } from './useFeed';
import type { FeedState } from './useFeedState';
import styles from './feed.module.css';

export { MUTE_MINUTES, pushWords } from './useAlertActions';

export interface FeedPanelProps {
  state: FeedState;
  /** The cameras listed: the one camera of its panel, or the grid's. */
  cameraIds: readonly string[];
  /** The cameras the sheet may choose among, with their names. */
  sheetCameras: readonly SheetCamera[];
  cameraName: CameraNaming;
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
 * The Feed tab beside the timeline: the picker, the filter's button with the count
 * of conditions set, the view's "⋯" (save as view, rename, delete), and the list.
 */
export function FeedPanel({
  state,
  cameraIds,
  sheetCameras,
  cameraName,
  clock,
  leadInMs,
  onPlay,
  now,
  day,
  enabled,
  chips = false,
  shows,
}: FeedPanelProps) {
  const feed = useFeed(state.show, state.filter, cameraIds, enabled, state.time, clock);
  // The list keeps to the kinds the timeline's event filter shows.
  const shownRows = useMemo(
    () => (shows === undefined ? feed.rows : feed.rows.filter((row) => shows(rowEvent(row)))),
    [feed.rows, shows],
  );
  const [sheet, setSheet] = useState(false);
  const count = conditionCount(state.filter, state.time);
  const { onWhy, onMute, layer } = useAlertActions(clock);

  return (
    <div className={styles.feedPanel} data-testid="feed-panel">
      <div className={styles.feedBar}>
        <FeedPicker
          choice={state.choice}
          onChoose={state.choose}
          lists={state.filters.lists}
          chips={chips}
        />
        <span className={styles.feedBarActions}>
          <Button
            icon
            aria-label={count === 0 ? 'Filter' : `Filter, ${String(count)} set`}
            title="Filter"
            onClick={() => {
              setSheet(true);
            }}
          >
            <Icon icon={SlidersHorizontal} />
            {count > 0 && (
              <span className={styles.feedCount} aria-hidden="true">
                {count}
              </span>
            )}
          </Button>
        </span>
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
        onMore={feed.more}
        now={now}
        day={day}
        onWhy={onWhy}
        onMute={onMute}
      />
      {sheet && (
        <FilterSheet
          show={state.show}
          filter={state.filter}
          onChange={state.setFilter}
          time={state.time}
          onTimeChange={state.setTime}
          cameras={sheetCameras}
          onClose={() => {
            setSheet(false);
          }}
        />
      )}
      {layer}
    </div>
  );
}

