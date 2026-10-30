import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel, CountedType } from '../../api/types';
import { drawsMark, useEventKinds } from '../../events/useKindClasses';
import { useEventStream } from '../logsData';
import {
  EVENT_DELAY_MS,
  MARK_CAP,
  PRUNE_EVERY_MS,
  keepNewer,
  type EventMarks,
} from './useEventMarks';

/*
 * The marks of the grid's timeline (the multi-tile scroller): the Alerts of the grid's cameras,
 * never their plain detections. An Alert is an event whose type is in the
 * camera's `events.counted` (global, with the camera's override), which the server tells every
 * user for the cameras they may see (`GET events/counted`). The events come from ONE search for
 * all the cameras and the types that alert on any of them, for the view and a span either side,
 * once the view has rested (as the coverage's ask does); new ones come from the events socket.
 */

/** What one page of the search holds (its most). */
export const GRID_PAGE = 200;
/** The most cameras and types one search may name (`EventFilter.MaxCameras`, `MaxTypes`, `MaxSources`). */
export const SEARCH_MOST = 64;
/** The most pages one view's searches read: far more than the cap's worth of Alerts. */
export const GRID_MOST_PAGES = 4 * (MARK_CAP / GRID_PAGE);
const RETRY_MS = 2000;
const RETRY_MAX_MS = 30_000;

/** True when the list counts this event's type: by its kind, or every kind of its source. */
export const countsType = (
  list: readonly CountedType[] | undefined,
  source: string,
  kind: string,
) =>
  list?.some((item) => item.source === source && (item.kind === undefined || item.kind === kind)) ??
  false;

/** One search: the cameras it names (none is any), and the Alert types it asks for. */
export interface GridSearch {
  cameras: string[];
  sources: string[];
  types: string[];
}

/**
 * The searches of the grid's Alerts: one for each set of cameras that count the same types
 * (usually one, as every camera takes the global list unless it overrides it), so that one
 * camera's whole source never brings every other camera's plain detections.
 */
export function gridSearchesOf(
  cameraIds: readonly string[],
  counted: ReadonlyMap<string, readonly CountedType[]>,
): GridSearch[] {
  const groups = new Map<string, string[]>();
  for (const id of cameraIds) {
    const list = counted.get(id) ?? [];
    const key = list
      .map((item) => `${item.source}.${item.kind ?? '*'}`)
      .sort()
      .join(' ');
    groups.set(key, [...(groups.get(key) ?? []), id]);
  }
  return [...groups.values()].flatMap((ids) => {
    const search = gridSearchOf(ids, counted);
    return search === null ? [] : [search];
  });
}

/** What one search asks for: the cameras (all when more than it may name), and the Alert types. */
export function gridSearchOf(
  cameraIds: readonly string[],
  counted: ReadonlyMap<string, readonly CountedType[]>,
): GridSearch | null {
  const sources = new Set<string>();
  const types = new Set<string>();
  for (const id of cameraIds) {
    for (const item of counted.get(id) ?? []) {
      if (item.kind === undefined) sources.add(item.source);
      else types.add(`${item.source}.${item.kind}`);
    }
  }
  // Nothing alerts on these cameras: nothing to ask for.
  if (sources.size + types.size === 0) return null;
  // A type whose whole source is asked for is asked for already.
  for (const type of types) if (sources.has(type.slice(0, type.indexOf('.')))) types.delete(type);
  // More than one search may name: every camera, or every alarm type; the marks keep the grid's
  // Alerts of what comes back.
  const many = sources.size > SEARCH_MOST || types.size > SEARCH_MOST;
  return {
    cameras: cameraIds.length > SEARCH_MOST ? [] : [...cameraIds],
    sources: many ? [] : [...sources],
    types: many ? [] : [...types],
  };
}

interface Asked {
  key: string;
  fromMs: number;
  toMs: number;
}

const covers = (asked: Asked | null, key: string, fromMs: number, toMs: number) =>
  asked !== null && asked.key === key && asked.fromMs <= fromMs && asked.toMs >= toMs;

function prune(events: Map<string, BoxEventModel>, keepFrom: number, keepTo: number) {
  for (const [id, event] of events) {
    const start = Date.parse(event.start);
    const end = event.end === null ? Infinity : Date.parse(event.end);
    if (end < keepFrom || start > keepTo) events.delete(id);
  }
}

/**
 * The Alerts of the grid's cameras for the time the scroller shows, at most `MARK_CAP` of them.
 * `cameraIds` are the cameras whose marks are shown (View options may leave some out).
 */
export function useGridEventMarks(
  cameraIds: readonly string[],
  enabled: boolean,
  fromMs: number,
  toMs: number,
): EventMarks {
  const api = useApi();
  const { classes } = useEventKinds(enabled);
  const key = cameraIds.join(' ');
  const [counted, setCounted] = useState<ReadonlyMap<string, readonly CountedType[]> | null>(null);
  const [countedFailed, setCountedFailed] = useState(false);
  const [held, setHeld] = useState<{
    key: string;
    events: ReadonlyMap<string, BoxEventModel>;
    tooMany: boolean;
    failed: boolean;
    loaded: { fromMs: number; toMs: number } | null;
  }>({ key, events: new Map(), tooMany: false, failed: false, loaded: null });
  const asked = useRef<Asked | null>(null);
  const view = useRef({ fromMs, toMs });
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** Which ask is the latest: an answer of an earlier one is ignored. */
  const ticket = useRef(0);
  const failures = useRef(0);
  const lastPrune = useRef(0);
  const [attempt, setAttempt] = useState(0);

  if (held.key !== key) {
    setHeld({ key, events: new Map(), tooMany: false, failed: false, loaded: null });
  }

  useEffect(() => {
    view.current = { fromMs, toMs };
  });

  // Which types alert on which camera: asked once the marks are on, and again after a resync.
  useEffect(() => {
    if (!enabled) return;
    let live = true;
    api.listCountedEvents().then(
      (items) => {
        if (!live) return;
        setCounted(new Map(items.map((item) => [item.camera, item.counted])));
        setCountedFailed(false);
      },
      () => {
        if (live) setCountedFailed(true);
      },
    );
    return () => {
      live = false;
    };
  }, [api, enabled, attempt]);

  const run = useCallback(() => {
    if (counted === null) return;
    const { fromMs: from, toMs: to } = view.current;
    if (covers(asked.current, key, from, to)) return;
    const span = Math.max(1, to - from);
    const range: Asked = { key, fromMs: from - span, toMs: to + span };
    asked.current = range;
    const mine = ++ticket.current;
    const ids = key === '' ? [] : key.split(' ');
    const searches = gridSearchesOf(ids, counted);
    // Only the grid's Alerts count toward the cap: a search that had to ask wider (more cameras
    // or types than it may name) brings others, which are dropped before they are counted.
    const alerts = (event: BoxEventModel) =>
      event.cameraId !== null &&
      ids.includes(event.cameraId) &&
      countsType(counted.get(event.cameraId), event.source, event.kind);
    void (async () => {
      const found: BoxEventModel[] = [];
      let tooMany = false;
      let pages = 0;
      for (const search of searches) {
        let before: string | undefined;
        for (;;) {
          const page = await api.searchEvents({
            from: new Date(range.fromMs).toISOString(),
            to: new Date(range.toMs).toISOString(),
            ...(search.cameras.length > 0 ? { cameras: search.cameras } : {}),
            ...(search.sources.length > 0 ? { sources: search.sources } : {}),
            ...(search.types.length > 0 ? { types: search.types } : {}),
            limit: GRID_PAGE,
            ...(before ? { before } : {}),
          });
          pages += 1;
          found.push(...page.items.map((hit) => hit.event).filter(alerts));
          before = page.next;
          if (before === undefined) break;
          if (found.length >= MARK_CAP || pages >= GRID_MOST_PAGES) {
            tooMany = true;
            break;
          }
        }
        if (tooMany) break;
      }
      return { found, tooMany };
    })().then(
      ({ found, tooMany }) => {
        if (mine !== ticket.current) return;
        failures.current = 0;
        setHeld((last) => {
          if (last.key !== key) return last;
          const next = new Map(last.events);
          // A fetched copy never replaces a newer one from the socket (one with an end).
          for (const event of found.slice(0, MARK_CAP)) {
            next.set(event.id, keepNewer(next.get(event.id), event));
          }
          prune(next, range.fromMs - span, range.toMs + span);
          return {
            key,
            events: next,
            tooMany,
            failed: false,
            loaded: { fromMs: range.fromMs, toMs: range.toMs },
          };
        });
      },
      () => {
        if (mine !== ticket.current) return;
        failures.current += 1;
        asked.current = null;
        setHeld((last) => (last.key === key ? { ...last, failed: true } : last));
      },
    );
  }, [api, key, counted]);

  useEffect(() => {
    if (!enabled || counted === null || timer.current !== null) return;
    if (covers(asked.current, key, fromMs, toMs)) return;
    const delay =
      failures.current === 0
        ? EVENT_DELAY_MS
        : Math.min(RETRY_MS * 2 ** (failures.current - 1), RETRY_MAX_MS);
    timer.current = setTimeout(() => {
      timer.current = null;
      run();
    }, delay);
  }, [enabled, key, counted, fromMs, toMs, run, attempt]);

  // Other cameras, other Alert types, or marks switched off: what was asked for is dropped.
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
      timer.current = null;
      asked.current = null;
      ticket.current += 1;
      failures.current = 0;
    },
    [key, enabled, counted],
  );

  const isAlert = useCallback(
    (event: BoxEventModel) =>
      event.cameraId !== null &&
      key.split(' ').includes(event.cameraId) &&
      countsType(counted?.get(event.cameraId), event.source, event.kind),
    [key, counted],
  );

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (!isAlert(event)) return;
      // Kept on the rule of the fetched ones: pruned once a minute, or when more than the cap.
      const at = Date.now();
      const due = at - lastPrune.current > PRUNE_EVERY_MS;
      if (due) lastPrune.current = at;
      const { fromMs: from, toMs: to } = view.current;
      const span = Math.max(1, to - from);
      setHeld((last) => {
        if (last.key !== key) return last;
        const next = new Map(last.events);
        next.set(event.id, event);
        if (due || next.size > MARK_CAP) prune(next, from - 2 * span, to + 2 * span);
        return { ...last, events: next };
      });
    },
    [isAlert, key],
  );
  const onResync = useCallback(() => {
    asked.current = null;
    setAttempt((count) => count + 1);
  }, []);
  useEventStream(enabled, api.eventsSocketUrl(), onEvent, onResync);

  const events = useMemo(
    () =>
      !enabled || held.key !== key
        ? []
        : [...held.events.values()]
            .filter((event) => isAlert(event) && drawsMark(classes, event))
            .slice(0, MARK_CAP),
    [enabled, held, key, isAlert, classes],
  );
  if (!enabled || held.key !== key) {
    return { events, tooMany: false, failed: false, loaded: null };
  }
  return {
    events,
    tooMany: held.tooMany,
    failed: held.failed || countedFailed,
    loaded: held.loaded,
  };
}
