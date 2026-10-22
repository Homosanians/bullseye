import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { useApi } from '../api/context';
import type { StreamRole } from '../api/types';
import { toSpans } from '../video/playbackSchedule';
import type { LoadedCoverage } from './nextFootage';
import type { TimeCell } from './playback';
import { footageOf, MINUTE, neighboursIn, SECOND, type Neighbours } from './stepping';

/** What the screen knows of the recordings around the moment, and whether the box must be asked. */
export interface NeighbourSnapshot {
  neighbours: Neighbours | null;
  /** Where the box is to be asked for the next footage from; null when the coverage said enough. */
  ask: number | null;
}

const NONE: NeighbourSnapshot = { neighbours: null, ask: null };

/**
 * The recordings around a moment from the coverage held, and the sign that the coverage does
 * not reach far enough forward to say there is none (it ends before now).
 */
export function neighbourSnapshot(
  loaded: LoadedCoverage | null,
  deviceId: string,
  at: number | null,
  nowMs: number,
): NeighbourSnapshot {
  if (at === null || loaded?.deviceId !== deviceId || at < loaded.fromMs || at >= loaded.toMs) {
    return NONE;
  }
  const footage = footageOf(loaded.value) ?? [];
  const neighbours = neighboursIn(footage, at);
  // Nothing later in the range held, which stops short of now: the box may know of more.
  const ask = neighbours.next === null && loaded.toMs < nowMs - MINUTE ? neighbours.anchor : null;
  return { neighbours, ask };
}

function same(a: NeighbourSnapshot, b: NeighbourSnapshot): boolean {
  const x = a.neighbours;
  const y = b.neighbours;
  if (a.ask !== b.ask) return false;
  if (x === null || y === null) return x === y;
  return (
    x.next === y.next &&
    x.previous === y.previous &&
    x.previousEnd === y.previousEnd &&
    x.inGap === y.inGap &&
    x.anchor === y.anchor
  );
}

export interface UseNeighboursOptions {
  /** The picture's time, ticking while it plays. */
  time: TimeCell;
  /** The moment the address asks for, until the picture has a time. */
  fallbackAt: number | null;
  /** The coverage the scroller holds. */
  coverage: LoadedCoverage | null;
  deviceId: string | null;
  roles: readonly StreamRole[];
  /** False in live: there is no moment. */
  active: boolean;
}

/**
 * The recordings before and after the moment of the picture (Task 67: the "Next recording" and
 * "Previous recording" buttons and the N and P keys). Read from the coverage the scroller holds;
 * where that stops short of now and has nothing later, the box's index is asked once for the
 * next footage (`footage/next`, Task 45). The caller draws again only when the answer changes,
 * not at every tick of the picture.
 */
export function useNeighbours({
  time,
  fallbackAt,
  coverage,
  deviceId,
  roles,
  active,
}: UseNeighboursOptions): Neighbours | null {
  const api = useApi();
  const cache = useRef<NeighbourSnapshot>(NONE);
  const snapshot = useCallback((): NeighbourSnapshot => {
    const made =
      !active || deviceId === null
        ? NONE
        : neighbourSnapshot(coverage, deviceId, time.value ?? fallbackAt, Date.now());
    if (same(cache.current, made)) return cache.current;
    cache.current = made;
    return made;
  }, [active, coverage, deviceId, fallbackAt, time]);
  const { neighbours, ask } = useSyncExternalStore(time.subscribe, snapshot);

  // The box's answer, for one place it was asked from.
  const [answer, setAnswer] = useState<{ key: string; next: number | null } | null>(null);
  const rolesKey = roles.join(',');
  const key = ask === null || deviceId === null ? null : `${deviceId}:${rolesKey}:${String(ask)}`;
  useEffect(() => {
    if (key === null || ask === null || deviceId === null) return;
    let current = true;
    const asked = rolesKey.split(',').filter((role): role is StreamRole => role !== '');
    void Promise.all(
      asked.map((stream) =>
        api.nextFootage(deviceId, { stream, after: new Date(ask).toISOString(), count: 2 }).then(
          (ranges) => toSpans(ranges).find((span) => span.endMs > ask + SECOND)?.startMs ?? null,
          () => null,
        ),
      ),
    ).then((starts) => {
      if (!current) return;
      const found = starts.filter((start): start is number => start !== null);
      setAnswer({ key, next: found.length > 0 ? Math.max(Math.min(...found), ask) : null });
    });
    return () => {
      current = false;
    };
  }, [api, ask, deviceId, key, rolesKey]);

  return useMemo(() => {
    if (neighbours === null) return null;
    if (neighbours.next !== null || key === null || answer?.key !== key) return neighbours;
    return { ...neighbours, next: answer.next };
  }, [neighbours, key, answer]);
}
