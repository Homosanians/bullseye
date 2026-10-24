import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { BoxEventModel } from '../../api/types';
import { isMarkSource } from '../../events/eventKinds';
import { useEventStream } from '../logsData';

interface Loaded {
  deviceId: string;
  fromMs: number;
  toMs: number;
}

/** What the server is asked for at most in one call. */
const LIMIT = 500;

const covers = (loaded: Loaded | null, deviceId: string, fromMs: number, toMs: number) =>
  loaded !== null && loaded.deviceId === deviceId && loaded.fromMs <= fromMs && loaded.toMs >= toMs;

/**
 * The camera events of one camera for the time the scroller shows. They are asked for by
 * `listEvents` with the camera and the visible range (a screen either side as well, so a pan is
 * not a wait), and new ones come from the events socket. The server decides what the user may
 * see; this adds no rule of its own. A call that failed is not repeated until the view leaves
 * the range it asked for, or the socket comes back.
 */
export function useEventMarks(
  deviceId: string,
  enabled: boolean,
  fromMs: number,
  toMs: number,
): BoxEventModel[] {
  const api = useApi();
  const [held, setHeld] = useState<{
    deviceId: string;
    events: ReadonlyMap<string, BoxEventModel>;
  }>({ deviceId, events: new Map() });
  const asked = useRef<Loaded | null>(null);
  const [attempt, setAttempt] = useState(0);

  if (held.deviceId !== deviceId) {
    // Another camera: nothing of the last one is kept (the window asked for names its camera).
    setHeld({ deviceId, events: new Map() });
  }

  useEffect(() => {
    if (!enabled || covers(asked.current, deviceId, fromMs, toMs)) return;
    const span = Math.max(1, toMs - fromMs);
    const range: Loaded = { deviceId, fromMs: fromMs - span, toMs: toMs + span };
    asked.current = range;
    api
      .listEvents({
        camera: deviceId,
        from: new Date(range.fromMs).toISOString(),
        to: new Date(range.toMs).toISOString(),
        limit: LIMIT,
      })
      .then(
        (list) => {
          setHeld((last) => {
            if (last.deviceId !== deviceId) return last;
            const next = new Map(last.events);
            for (const event of list) next.set(event.id, event);
            return { deviceId, events: next };
          });
        },
        () => undefined,
      );
  }, [api, deviceId, enabled, fromMs, toMs, attempt]);

  const onEvent = useCallback(
    (event: BoxEventModel) => {
      if (event.cameraId !== deviceId) return;
      setHeld((last) => {
        if (last.deviceId !== deviceId) return last;
        const next = new Map(last.events);
        next.set(event.id, event);
        return { deviceId, events: next };
      });
    },
    [deviceId],
  );
  const onResync = useCallback(() => {
    asked.current = null;
    setAttempt((count) => count + 1);
  }, []);
  useEventStream(enabled, api.eventsSocketUrl(), onEvent, onResync);

  if (!enabled || held.deviceId !== deviceId) return [];
  return [...held.events.values()].filter(
    (event) => event.cameraId === deviceId && isMarkSource(event.source),
  );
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
