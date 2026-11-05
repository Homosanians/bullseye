import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../api/context';
import { FEED_MAX_LIMIT, type FeedFilter, type FeedRow, type FeedShow } from '../api/types';
import {
  EVENT_DELAY_MS,
  EVENT_LOOKBACK_MS,
  MARK_CAP,
  type EventMarks,
} from '../screens/timeline/useEventMarks';
import { useEventStream } from '../screens/logsData';
import { drawsMark, useEventKinds } from '../events/useKindClasses';
import { filterFor, rowEvents, scopedFilter } from './feedRows';
import { FEED_REFRESH_MS } from './useFeed';

/** The most pages one view reads: past the cap's worth of marks. */
const MAX_PAGES = Math.ceil(MARK_CAP / FEED_MAX_LIMIT) + 1;

interface Range {
  key: string;
  fromMs: number;
  toMs: number;
}

interface Held {
  key: string;
  rows: FeedRow[];
  tooMany: boolean;
  failed: boolean;
  loaded: { fromMs: number; toMs: number } | null;
}

const fresh = (key: string): Held => ({
  key,
  rows: [],
  tooMany: false,
  failed: false,
  loaded: null,
});

/**
 * The marks of a timeline from the feed: the Alerts or the Detections of its
 * cameras for the time it shows and a span either side, read once the view has rested, as events
 * (`rowEvents`), so the scale, the pictures and the phone strip draw them as they draw any event.
 * One reading for every screen that marks alerts: the one camera's scale, the grid's and the
 * phone's strip. A new event on the socket reads the range again.
 */
export function useFeedMarks(
  show: FeedShow,
  filter: FeedFilter,
  cameras: readonly string[],
  enabled: boolean,
  fromMs: number,
  toMs: number,
): EventMarks {
  const api = useApi();
  const asked = useMemo(
    () => filterFor(show, scopedFilter(filter, cameras)),
    [show, filter, cameras],
  );
  // No camera is no mark (an empty list would ask for every camera).
  const on = enabled && cameras.length > 0;
  const key = `${show}|${JSON.stringify(asked)}`;
  const [held, setHeld] = useState<Held>(() => fresh(key));
  const current = held.key === key ? held : fresh(key);
  if (held.key !== key) setHeld(current);
  const range = useRef<Range | null>(null);
  const view = useRef({ fromMs, toMs });
  const ticket = useRef(0);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    view.current = { fromMs, toMs };
  });

  const run = useCallback(
    (force: boolean) => {
      const { fromMs: from, toMs: to } = view.current;
      const last = range.current;
      if (!force && last !== null && last.key === key && last.fromMs <= from && last.toMs >= to) {
        return;
      }
      const span = Math.max(1, to - from);
      const next: Range = { key, fromMs: from - span, toMs: to + span };
      range.current = next;
      const mine = ++ticket.current;
      void (async () => {
        const found: FeedRow[] = [];
        let before: string | undefined;
        let tooMany = false;
        for (let page = 0; page < MAX_PAGES; page++) {
          const answer = await api.getFeed(show, asked, {
            from: new Date(next.fromMs - EVENT_LOOKBACK_MS).toISOString(),
            to: new Date(next.toMs).toISOString(),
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
        return { found, tooMany };
      })().then(
        ({ found, tooMany }) => {
          if (mine !== ticket.current) return;
          setHeld({
            key,
            rows: found.slice(0, MARK_CAP),
            tooMany,
            failed: false,
            loaded: { fromMs: next.fromMs, toMs: next.toMs },
          });
        },
        () => {
          if (mine !== ticket.current) return;
          range.current = null;
          setHeld((was) => (was.key === key ? { ...was, failed: true } : was));
        },
      );
    },
    [api, show, asked, key],
  );

  // Off, the range is forgotten: turned on again, the marks are read afresh.
  useEffect(() => {
    if (!on) range.current = null;
  }, [on]);

  // Once the view has rested, as the coverage's; a range already read is not read again.
  useEffect(() => {
    if (!on) return;
    const timer = setTimeout(() => {
      run(false);
    }, EVENT_DELAY_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [on, run, fromMs, toMs, attempt]);

  const refresh = useRef<ReturnType<typeof setTimeout> | null>(null);
  const inScope = useMemo(() => new Set(cameras), [cameras]);
  const onEvent = useCallback(
    (event: { cameraId: string | null }) => {
      if (event.cameraId === null || !inScope.has(event.cameraId)) return;
      if (refresh.current !== null) return;
      refresh.current = setTimeout(() => {
        refresh.current = null;
        run(true);
      }, FEED_REFRESH_MS);
    },
    [inScope, run],
  );
  const onResync = useCallback(() => {
    range.current = null;
    setAttempt((count) => count + 1);
  }, []);
  useEventStream(on, api.eventsSocketUrl(), onEvent, onResync);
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
  const events = useMemo(
    () =>
      on
        ? rowEvents(
            current.rows.filter((row) => row.cameraId !== null && inScope.has(row.cameraId)),
          ).filter((event) => show !== 'all' || drawsMark(classes, event))
        : [],
    [on, current.rows, inScope, show, classes],
  );
  if (!on) return { events, tooMany: false, failed: false, loaded: null };
  return { events, tooMany: current.tooMany, failed: current.failed, loaded: current.loaded };
}
