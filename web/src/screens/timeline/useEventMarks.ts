import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { isDrawnSource } from '../../events/eventKinds';
import { drawsMark, useEventKinds } from '../../events/useKindClasses';
import { useEventStream } from '../logsData';

interface Asked {
  deviceId: string;
  fromMs: number;
  toMs: number;
}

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
const RETRY_MS = 2000;
const RETRY_MAX_MS = 30_000;

const covers = (asked: Asked | null, deviceId: string, fromMs: number, toMs: number) =>
  asked !== null && asked.deviceId === deviceId && asked.fromMs <= fromMs && asked.toMs >= toMs;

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
   * The time the last answer covered (the view and a span either side), or null before one came:
   * the part of the view outside it is still on its way, and the scroller draws a skeleton there.
   */
  loaded: { fromMs: number; toMs: number } | null;
}

/**
 * The camera events of one camera for the time the scroller shows. They are asked for by
 * `listEvents` (paged until the range is read) once the view has rested, for the view and a span
 * either side of it, and new ones come from the events socket. The server decides what the user
 * may see; this adds no rule of its own. Only about two spans around the view are kept.
 */
export function useEventMarks(
  deviceId: string,
  enabled: boolean,
  fromMs: number,
  toMs: number,
): EventMarks {
  const api = useApi();
  // A camera's status reports (a restart, its processor load) are kept, but never drawn as marks.
  const { classes, note } = useEventKinds(enabled);
  const [held, setHeld] = useState<{
    deviceId: string;
    events: ReadonlyMap<string, BoxEventModel>;
    tooMany: boolean;
    failed: boolean;
    loaded: { fromMs: number; toMs: number } | null;
  }>({ deviceId, events: new Map(), tooMany: false, failed: false, loaded: null });
  const asked = useRef<Asked | null>(null);
  const view = useRef({ fromMs, toMs });
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** Which ask is the latest: an answer of an earlier one is ignored. */
  const ticket = useRef(0);
  const failures = useRef(0);
  /** When the held events were last pruned (`Date.now()`). */
  const lastPrune = useRef(0);
  const [attempt, setAttempt] = useState(0);

  if (held.deviceId !== deviceId) {
    // Another camera: nothing of the last one is kept (the window asked for names its camera).
    setHeld({ deviceId, events: new Map(), tooMany: false, failed: false, loaded: null });
  }

  useEffect(() => {
    view.current = { fromMs, toMs };
  });

  const run = useCallback(() => {
    const { fromMs: from, toMs: to } = view.current;
    if (covers(asked.current, deviceId, from, to)) return;
    const span = Math.max(1, to - from);
    const range: Asked = { deviceId, fromMs: from - span, toMs: to + span };
    asked.current = range;
    const mine = ++ticket.current;
    void (async () => {
      const found: BoxEventModel[] = [];
      let before: string | undefined;
      let tooMany = false;
      for (;;) {
        const page = await api.listEventsPage({
          camera: deviceId,
          from: new Date(range.fromMs - EVENT_LOOKBACK_MS).toISOString(),
          to: new Date(range.toMs).toISOString(),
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
      return { found, tooMany };
    })().then(
      ({ found, tooMany }) => {
        if (mine !== ticket.current) return;
        failures.current = 0;
        setHeld((last) => {
          if (last.deviceId !== deviceId) return last;
          const next = new Map(last.events);
          for (const event of found.slice(0, MARK_CAP)) {
            next.set(event.id, keepNewer(next.get(event.id), event));
          }
          // Only what is near the view stays: an event that ended long before, or starts long after.
          prune(next, range.fromMs - span, range.toMs + span);
          return {
            deviceId,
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
        setHeld((last) => (last.deviceId === deviceId ? { ...last, failed: true } : last));
      },
    );
  }, [api, deviceId]);

  useEffect(() => {
    if (!enabled || timer.current !== null) return;
    if (covers(asked.current, deviceId, fromMs, toMs)) return;
    const delay =
      failures.current === 0
        ? EVENT_DELAY_MS
        : Math.min(RETRY_MS * 2 ** (failures.current - 1), RETRY_MAX_MS);
    timer.current = setTimeout(() => {
      timer.current = null;
      run();
    }, delay);
  }, [enabled, deviceId, fromMs, toMs, run, attempt]);

  // Another camera, or marks switched off: what was asked for and what is waiting is dropped.
  useEffect(
    () => () => {
      if (timer.current !== null) clearTimeout(timer.current);
      timer.current = null;
      asked.current = null;
      ticket.current += 1;
      failures.current = 0;
    },
    [deviceId, enabled],
  );

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (event.cameraId !== deviceId) return;
      // The events that come over the socket are kept on the same rule as the fetched ones: pruned
      // once a minute (decided here, not in the update), or at once when there are more than the
      // marks hold.
      const at = Date.now();
      const due = at - lastPrune.current > PRUNE_EVERY_MS;
      if (due) lastPrune.current = at;
      const { fromMs: from, toMs: to } = view.current;
      const span = Math.max(1, to - from);
      setHeld((last) => {
        if (last.deviceId !== deviceId) return last;
        const next = new Map(last.events);
        next.set(event.id, event);
        if (due || next.size > MARK_CAP) prune(next, from - 2 * span, to + 2 * span);
        return { ...last, events: next };
      });
    },
    [deviceId],
  );
  const onResync = useCallback(() => {
    asked.current = null;
    setAttempt((count) => count + 1);
  }, []);
  useEventStream(enabled, api.eventsSocketUrl(), onEvent, onResync);

  const events = useMemo(
    () =>
      !enabled || held.deviceId !== deviceId
        ? []
        : [...held.events.values()].filter(
            (event) => event.cameraId === deviceId && drawsMark(classes, event),
          ),
    [enabled, held, deviceId, classes],
  );
  // A camera kind the server has not classed yet asks for the kinds again (once), so it is drawn
  // when it is an alarm without waiting for a reload.
  useEffect(() => {
    for (const event of held.events.values()) {
      if (isDrawnSource(event.source)) note(event.source, event.kind);
    }
  }, [held, note]);
  if (!enabled || held.deviceId !== deviceId) {
    return { events, tooMany: false, failed: false, loaded: null };
  }
  return { events, tooMany: held.tooMany, failed: held.failed, loaded: held.loaded };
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
