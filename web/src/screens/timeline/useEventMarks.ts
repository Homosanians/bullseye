import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { isDrawnSource } from '../../events/eventKinds';
import { useLiveEventQuery } from '../../events/liveEvents';
import { drawsMark, useEventKinds } from '../../events/useKindClasses';
import { useTimeBlocks } from './useTimeBlocks';

/**
 * How far before the view an event may have started and still be on it. The server lists events
 * by their start, and has no query for "overlapping" yet (Phase 1c Task 2 defines one), so the
 * marks ask from this much earlier and keep the ones whose end reaches the view. An event longer
 * than this that began even earlier is missed until then.
 */
export const EVENT_LOOKBACK_MS = 6 * 3_600_000;

/** What the server answers in one page, and the most marks of one camera that are kept and drawn. */
const PAGE = 500;
export const MARK_CAP = 2000;

/** The wait before the events of a new view are asked for, as the coverage's is. */
export const EVENT_DELAY_MS = 300;
/** How often the events that came over the socket are looked through for ones far from the view. */
export const PRUNE_EVERY_MS = 60_000;

/** A fetched event never replaces a newer one of the same id (one with an end beats one without). */
export function keepNewer(held: BoxEventModel | undefined, incoming: BoxEventModel): BoxEventModel {
  if (held !== undefined && held.end !== null && incoming.end === null) return held;
  return incoming;
}

/** Takes out what is far from the view: an event that ended before `keepFrom`, or starts after `keepTo`. */
function prune(events: Map<string, BoxEventModel>, keepFrom: number, keepTo: number) {
  for (const [id, event] of events) {
    const start = Date.parse(event.start);
    const end = event.end === null ? Infinity : Date.parse(event.end);
    if (end < keepFrom || start > keepTo) events.delete(id);
  }
}

export interface EventMarks {
  events: BoxEventModel[];
  /** More events than the marks hold: the view is too wide to mark. */
  tooMany: boolean;
  /** The last ask failed; it is made again with the next change of the view. */
  failed: boolean;
  /**
   * The time the blocks drawn (or failed) cover, or null when none is: the part of the view
   * outside them is still on its way, and the scroller draws a skeleton there.
   */
  loaded: readonly { fromMs: number; toMs: number }[] | null;
}

/** One block's events, as the server listed them by their start. */
interface EventBlock {
  events: BoxEventModel[];
  tooMany: boolean;
}

/** The events heard over the socket, per camera, of each box (its API client). */
const heardStores = new WeakMap<object, Map<string, ReadonlyMap<string, BoxEventModel>>>();

/**
 * The events a box's socket said of each camera, kept for the page's life as its blocks are
 * (timeBlocks.ts): a scroller that comes back draws them at once, though the block it reads again
 * from the store was read before they were said.
 */
function heardOf(api: object): Map<string, ReadonlyMap<string, BoxEventModel>> {
  let heard = heardStores.get(api);
  if (heard === undefined) {
    heard = new Map();
    heardStores.set(api, heard);
  }
  return heard;
}

/**
 * The camera events of one camera for the time the scroller shows, in blocks of time kept for the
 * page's life (timeBlocks.ts): each block is asked for by the events reader (paged
 * until it is read, by the events' start) once the view has rested, the ones the view shows and
 * those around it, and again by the owner's age rule; new ones come from the events socket (and
 * the block of now is asked again after the socket was dropped). An event that started in the block before the
 * view is found there: the blocks around the view are always asked for, and they are at least
 * `EVENT_LOOKBACK_MS` long. The server decides what the user may see; this adds no rule of its own.
 */
export function useEventMarks(
  deviceId: string,
  enabled: boolean,
  fromMs: number,
  toMs: number,
): EventMarks {
  const api = useApi();
  // Read through the shared live hook: it hears the events socket (`onEvent` and `onResync` below).
  const reader = useLiveEventQuery({
    enabled,
    onEvent: (event) => {
      onEvent(event);
    },
    onResync: () => {
      onResync();
    },
  });
  // A camera's status reports (a restart, its processor load) are kept, but never drawn as marks.
  const { classes, note } = useEventKinds(enabled);
  /**
   * The events that came over the socket, kept beside the blocks until a block holds them, and
   * kept for the page's life beside its blocks (`heardOf`).
   */
  const kept = heardOf(api);
  const [heard, setHeard] = useState<{
    deviceId: string;
    events: ReadonlyMap<string, BoxEventModel>;
    atMs: number;
  }>(() => ({ deviceId, events: kept.get(deviceId) ?? new Map(), atMs: 0 }));
  const view = useRef({ fromMs, toMs });
  /** When the events heard were last pruned (`Date.now()`). */
  const lastPrune = useRef(0);
  const [resync, setResync] = useState(0);

  if (heard.deviceId !== deviceId) {
    // Another camera: what was heard of it before, and nothing of the last one.
    setHeard({ deviceId, events: kept.get(deviceId) ?? new Map(), atMs: 0 });
  }

  useEffect(() => {
    view.current = { fromMs, toMs };
  });
  useEffect(() => {
    if (heard.atMs > 0) kept.set(heard.deviceId, heard.events);
  }, [kept, heard]);

  const fetchBlock = useCallback(
    async (from: number, to: number): Promise<EventBlock> => {
      const found: BoxEventModel[] = [];
      let before: string | undefined;
      let tooMany = false;
      for (;;) {
        const page = await reader.eventsPage({
          camera: deviceId,
          from: new Date(from).toISOString(),
          to: new Date(to).toISOString(),
          limit: PAGE,
          ...(before ? { before } : {}),
        });
        found.push(...page.items);
        before = page.next ?? (page.items.length >= PAGE ? page.items.at(-1)?.id : undefined);
        if (before === undefined) break;
        if (found.length >= MARK_CAP) {
          tooMany = true;
          break;
        }
      }
      return { events: found.slice(0, MARK_CAP), tooMany };
    },
    [reader, deviceId],
  );
  const blocks = useTimeBlocks(
    `events|${deviceId}`,
    enabled,
    fromMs,
    toMs,
    fetchBlock,
    // The socket's events are drawn as they come; after a drop, the block of now is asked again.
    resync,
  );

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (event.cameraId !== deviceId) return;
      // The events that come over the socket are pruned once a minute (decided here, not in the
      // update), or at once when there are more than the marks hold.
      const at = Date.now();
      const due = at - lastPrune.current > PRUNE_EVERY_MS;
      if (due) lastPrune.current = at;
      const { fromMs: from, toMs: to } = view.current;
      const span = Math.max(1, to - from);
      setHeard((last) => {
        if (last.deviceId !== deviceId) return last;
        const next = new Map(last.events);
        next.set(event.id, event);
        if (due || next.size > MARK_CAP) prune(next, from - 2 * span, to + 2 * span);
        return { deviceId, events: next, atMs: at };
      });
    },
    [deviceId],
  );
  const onResync = useCallback(() => {
    // Events may have been missed: the block of now is asked again.
    setResync(Date.now());
  }, []);

  const merged = useMemo(() => {
    const all = new Map<string, BoxEventModel>();
    for (const block of blocks.held) {
      for (const event of block.value.events)
        all.set(event.id, keepNewer(all.get(event.id), event));
    }
    if (heard.deviceId === deviceId) {
      for (const event of heard.events.values())
        all.set(event.id, keepNewer(all.get(event.id), event));
    }
    return all;
  }, [blocks.held, heard, deviceId]);

  const events = useMemo(
    () =>
      !enabled
        ? []
        : [...merged.values()].filter(
            (event) => event.cameraId === deviceId && drawsMark(classes, event),
          ),
    [enabled, merged, deviceId, classes],
  );
  // A camera kind the server has not classed yet asks for the kinds again (once), so it is drawn
  // when it is an alarm without waiting for a reload.
  useEffect(() => {
    for (const event of merged.values()) {
      if (isDrawnSource(event.source)) note(event.source, event.kind);
    }
  }, [merged, note]);
  if (!enabled) return { events, tooMany: false, failed: false, loaded: null };
  return {
    events,
    tooMany: blocks.held.some((block) => block.value.tooMany),
    failed: blocks.failed,
    loaded: blocks.settled,
  };
}

/** What the filter menu hides: a whole source (`onvif_profile_m`), or one of its kinds (`onvif_profile_m|person`). */
export function useMarkFilter() {
  const [hidden, setHidden] = useState<ReadonlySet<string>>(new Set());
  const toggle = useCallback((key: string) => {
    setHidden((last) => {
      const next = new Set(last);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  }, []);
  const shows = useCallback(
    (event: Pick<BoxEventModel, 'source' | 'kind'>) =>
      !hidden.has(event.source) && !hidden.has(`${event.source}|${event.kind}`),
    [hidden],
  );
  return { hidden, toggle, shows };
}
