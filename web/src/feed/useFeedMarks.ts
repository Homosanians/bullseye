import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { FEED_MAX_LIMIT, type FeedFilter, type FeedRow, type FeedShow } from '../api/types';
import { MARK_CAP, type EventMarks } from '../screens/timeline/useEventMarks';
import { useTimeBlocks } from '../screens/timeline/useTimeBlocks';
import { useLiveEventQuery } from '../events/liveEvents';
import { drawsMark, useEventKinds } from '../events/useKindClasses';
import { filterFor, rowEvents, scopedFilter } from './feedRows';
import { FEED_REFRESH_MS } from './useFeed';

/** The most pages one block reads: past the cap's worth of marks. */
const MAX_PAGES = Math.ceil(MARK_CAP / FEED_MAX_LIMIT) + 1;

/** One block's rows of the feed. */
interface FeedBlock {
  rows: FeedRow[];
  tooMany: boolean;
}

/**
 * The marks of a timeline from the feed: the Alerts or the Detections of its
 * cameras for the time it shows, read in blocks of time kept for the page's life (timeBlocks.ts:
 * the blocks shown, one either side, one more the way the view travels, and again by the owner's
 * age rule), as events (`rowEvents`), so the scale, the pictures and the phone strip draw them as
 * they draw any event. One reading for every screen that marks alerts: the one camera's scale, the
 * grid's and the phone's strip. A new event on the socket reads the block of now again.
 */
export function useFeedMarks(
  show: FeedShow,
  filter: FeedFilter,
  cameras: readonly string[],
  enabled: boolean,
  fromMs: number,
  toMs: number,
): EventMarks {
  const asked = useMemo(
    () => filterFor(show, scopedFilter(filter, cameras)),
    [show, filter, cameras],
  );
  // No camera is no mark (an empty list would ask for every camera).
  const on = enabled && cameras.length > 0;
  const key = `${show}|${JSON.stringify(asked)}`;
  /**
   * When an event of these cameras last came over the socket, or the socket came back; and where
   * the oldest of those events begins, whose block is read again with the block of now.
   */
  const [said, setSaid] = useState({ atMs: 0, fromMs: Number.POSITIVE_INFINITY });
  // Read through the shared live hook: it hears the events socket (`onEvent` and `onResync` below).
  const reader = useLiveEventQuery({
    enabled: on,
    onEvent: (event) => {
      onEvent(event);
    },
    onResync: () => {
      onResync();
    },
  });

  const fetchBlock = useCallback(
    async (from: number, to: number): Promise<FeedBlock> => {
      const found: FeedRow[] = [];
      let before: string | undefined;
      let tooMany = false;
      for (let page = 0; page < MAX_PAGES; page++) {
        const answer = await reader.feed(show, asked, {
          from: new Date(from).toISOString(),
          to: new Date(to).toISOString(),
          limit: FEED_MAX_LIMIT,
          ...(before ? { before } : {}),
        });
        found.push(...answer.items);
        before = answer.next;
        if (before === undefined) break;
        if (found.length >= MARK_CAP) {
          tooMany = true;
          break;
        }
      }
      return { rows: found.slice(0, MARK_CAP), tooMany };
    },
    [reader, show, asked],
  );
  const blocks = useTimeBlocks(`feed|${key}`, on, fromMs, toMs, fetchBlock, said.atMs, said.fromMs);

  const refresh = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** Where the oldest event heard since the last reading begins. */
  const heardFrom = useRef(Number.POSITIVE_INFINITY);
  const inScope = useMemo(() => new Set(cameras), [cameras]);
  const onEvent = useCallback(
    (event: { cameraId: string | null; start: string }) => {
      if (event.cameraId === null || !inScope.has(event.cameraId)) return;
      const startMs = Date.parse(event.start);
      if (startMs < heardFrom.current) heardFrom.current = startMs;
      if (refresh.current !== null) return;
      // A new event reads the block of now again, and the block it began in, once the feed has had
      // time to take it.
      refresh.current = setTimeout(() => {
        refresh.current = null;
        const fromMs = heardFrom.current;
        heardFrom.current = Number.POSITIVE_INFINITY;
        setSaid({ atMs: Date.now(), fromMs });
      }, FEED_REFRESH_MS);
    },
    [inScope],
  );
  const onResync = useCallback(() => {
    setSaid({ atMs: Date.now(), fromMs: Number.POSITIVE_INFINITY });
  }, []);
  useEffect(
    () => () => {
      if (refresh.current !== null) clearTimeout(refresh.current);
      refresh.current = null;
    },
    [],
  );

  // Kept to the cameras asked for (a scope wider than one list names asks for every camera); on
  // All events, without the camera's status reports, as the marks of events always were.
  const { classes } = useEventKinds(on && show === 'all');
  const rows = useMemo(() => {
    const byId = new Map<string, FeedRow>();
    for (const block of blocks.held) for (const row of block.value.rows) byId.set(row.id, row);
    return [...byId.values()];
  }, [blocks.held]);
  const events = useMemo(
    () =>
      on
        ? rowEvents(
            rows.filter((row) => row.cameraId !== null && inScope.has(row.cameraId)),
          ).filter((event) => show !== 'all' || drawsMark(classes, event))
        : [],
    [on, rows, inScope, show, classes],
  );
  if (!on) return { events, tooMany: false, failed: false, loaded: null };
  return {
    events,
    tooMany: blocks.held.some((block) => block.value.tooMany),
    failed: blocks.failed,
    loaded: blocks.settled,
  };
}
