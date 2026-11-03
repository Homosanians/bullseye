import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { isDrawnSource } from '../../events/eventKinds';
import { drawsMark, useEventKinds } from '../../events/useKindClasses';
import { useEventStream } from '../logsData';
import { keepNewer } from './useEventMarks';

/** How many events one page of the list asks for. */
export const DETECTION_PAGE = 50;

/** The most cameras one `GET events` names (`EventFilter.MaxCameras` on the server). */
export const MAX_QUERY_CAMERAS = 64;

export interface Detections {
  /** The detections loaded so far, the camera's and Bullseye's (the server's newest first, then the socket's). */
  events: BoxEventModel[];
  /**
   * The start of the oldest event read so far, shown or not (the filter may hide it): how far back
   * the list has read. Null before anything is read.
   */
  oldestMs: number | null;
  /** A page is on its way. */
  loading: boolean;
  /** Every event has been read, back to the oldest. */
  done: boolean;
  /** The last page failed; `more` asks for it again. */
  failed: boolean;
  /** Asks for the next (earlier) page, unless one is on its way or every event is read. */
  more: () => void;
}

interface Held {
  key: string;
  events: ReadonlyMap<string, BoxEventModel>;
  /** The id the next page continues below, or null once every event is read. */
  before: string | undefined | null;
  loading: boolean;
  failed: boolean;
}

const fresh = (key: string): Held => ({
  key,
  events: new Map(),
  before: undefined,
  loading: false,
  failed: false,
});

/**
 * One camera's detections (or the grid's cameras', in one list), for the Detections tab: newest
 * first and across days, never cut per day. They are read a page of events at a time with the server's keyset cursor
 * (`before`, the last id read), so events that arrive meanwhile never shift a page. The first page
 * is asked for at once; the earlier ones by `more` (the list's end in view, or a day picked further
 * back). New events come from the events socket. Status reports are left out, as on the marks.
 */
export function useDetections(
  /** The camera, or the grid's cameras: one paged query for the set. */
  cameras: string | readonly string[],
  enabled: boolean,
): Detections {
  const api = useApi();
  const { classes, note } = useEventKinds(enabled);
  const one = typeof cameras === 'string';
  // The set is one key (not its list, which is new at every reading of the devices), so that the
  // day is read again only when a camera is added or removed.
  const cameraKey = typeof cameras === 'string' ? cameras : [...cameras].sort().join(',');
  const shown = useMemo(
    () => new Set(one ? [cameraKey] : cameraKey.split(',').filter((id) => id !== '')),
    [one, cameraKey],
  );
  // A grid of no cameras asks for nothing: an empty set would be every camera's events.
  const asks = enabled && shown.size > 0;
  // Closing the tab drops what is held: reopened, the list is read again from its first page. The
  // time shown on the scale is not in the key: playing past midnight or scrubbing reads nothing again.
  const key = `${cameraKey}|${String(asks)}`;
  const [held, setHeld] = useState<Held>(() => fresh(key));
  /** Which ask is the latest: an answer for an earlier camera or reset is ignored. */
  const ticket = useRef(0);
  const asking = useRef(false);
  const [resets, setResets] = useState(0);

  if (held.key !== key) setHeld(fresh(key));

  // Another camera or a resync: what is on its way is dropped.
  useEffect(
    () => () => {
      ticket.current += 1;
      asking.current = false;
    },
    [key, asks, resets],
  );

  /** Asks for the page below `before` (the newest page when undefined). */
  const fetchPage = useCallback(
    (before: string | undefined) => {
      if (asking.current) return;
      asking.current = true;
      const mine = ++ticket.current;
      api
        .listEventsPage({
          // More cameras than one query names (the server's limit) ask for every camera the user
          // may see, in the same keyset pages; the set is kept here, as it is for the socket.
          ...(one
            ? { camera: cameraKey }
            : shown.size <= MAX_QUERY_CAMERAS
              ? { cameras: [...shown] }
              : {}),
          limit: DETECTION_PAGE,
          ...(before !== undefined ? { before } : {}),
        })
        .then(
          (page) => {
            if (mine !== ticket.current) return;
            asking.current = false;
            // A short page, or even an empty one, may still say where the scan stopped (`next`).
            const next =
              page.next ??
              (page.items.length >= DETECTION_PAGE ? page.items.at(-1)?.id : undefined);
            setHeld((last) => {
              if (last.key !== key) return last;
              const events = new Map(last.events);
              for (const event of page.items)
                events.set(event.id, keepNewer(events.get(event.id), event));
              return { key, events, before: next ?? null, loading: false, failed: false };
            });
          },
          () => {
            if (mine !== ticket.current) return;
            asking.current = false;
            setHeld((last) =>
              last.key === key ? { ...last, loading: false, failed: true } : last,
            );
          },
        );
    },
    [api, key, one, cameraKey, shown],
  );

  const more = useCallback(() => {
    if (!asks || asking.current) return;
    if (held.key !== key || held.before === null) return;
    setHeld((last) => (last.key === key ? { ...last, loading: true, failed: false } : last));
    fetchPage(held.before);
  }, [asks, held.key, held.before, key, fetchPage]);

  // The first page is asked for at once (its wait is shown while nothing is held).
  const starts = asks && held.key === key && held.before === undefined && !held.failed;
  useEffect(() => {
    if (starts) fetchPage(undefined);
  }, [starts, fetchPage, resets]);

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (event.cameraId === null || !shown.has(event.cameraId)) return;
      setHeld((last) => {
        if (last.key !== key) return last;
        const events = new Map(last.events);
        events.set(event.id, event);
        return { ...last, events };
      });
    },
    [shown, key],
  );
  const onResync = useCallback(() => {
    // Events may have been missed: the list is read again from its first page.
    setHeld(fresh(key));
    setResets((count) => count + 1);
  }, [key]);
  useEventStream(asks, api.eventsSocketUrl(), onEvent, onResync);

  const events = useMemo(
    () =>
      !asks || held.key !== key
        ? []
        : [...held.events.values()].filter(
            (event) =>
              event.cameraId !== null && shown.has(event.cameraId) && drawsMark(classes, event),
          ),
    [asks, held, key, shown, classes],
  );
  // A camera kind the server has not classed yet asks for the kinds again (once), so it is listed
  // when it is an alarm without waiting for a reload.
  useEffect(() => {
    for (const event of held.events.values()) {
      if (isDrawnSource(event.source)) note(event.source, event.kind);
    }
  }, [held, note]);
  const current = asks && held.key === key;
  // With no camera to ask for, the list is read at once, and empty.
  const nobody = enabled && !asks;
  const oldestMs = useMemo(() => {
    if (!current) return null;
    let oldest: number | null = null;
    for (const event of held.events.values()) {
      const start = Date.parse(event.start);
      if (oldest === null || start < oldest) oldest = start;
    }
    return oldest;
  }, [current, held]);
  return {
    events,
    oldestMs,
    loading: current ? held.loading || (held.before === undefined && !held.failed) : asks,
    done: nobody || (current && held.before === null),
    failed: current && held.failed,
    more,
  };
}
