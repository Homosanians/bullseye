import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { useApi } from '../api/context';
import type { StreamRole, TimeRange } from '../api/types';
import { toSpans } from '../video/playbackSchedule';
import type { LoadedCoverage } from './nextFootage';
import type { TimeCell } from './playback';
import { footageOf, MINUTE, neighboursIn, PREVIOUS_LEAD_MS, type Neighbours } from './stepping';

/** What the screen knows of the recordings around the moment, and what the box is to be asked. */
export interface NeighbourSnapshot {
  neighbours: Neighbours | null;
  /** Where the box is to be asked for the next footage from; null when the coverage said enough. */
  askNext: number | null;
  /** The moment the box is to be asked for the footage before; null when the coverage said enough. */
  askPrevious: number | null;
}

const NONE: NeighbourSnapshot = { neighbours: null, askNext: null, askPrevious: null };

/**
 * The recordings around a moment from the coverage held, and the signs that the coverage does
 * not say enough: it has nothing later though it stops short of now, or nothing earlier than a
 * gap though it may begin after the oldest footage.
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
  const neighbours = neighboursIn(footageOf(loaded.value) ?? [], at);
  return {
    neighbours,
    askNext: neighbours.next === null && loaded.toMs < nowMs - MINUTE ? neighbours.anchor : null,
    askPrevious: neighbours.inGap && neighbours.previous === null ? at : null,
  };
}

function same(a: NeighbourSnapshot, b: NeighbourSnapshot): boolean {
  const x = a.neighbours;
  const y = b.neighbours;
  if (a.askNext !== b.askNext || a.askPrevious !== b.askPrevious) return false;
  if (x === null || y === null) return x === y;
  return (
    x.next === y.next &&
    x.previous === y.previous &&
    x.previousEnd === y.previousEnd &&
    x.inGap === y.inGap &&
    x.anchor === y.anchor
  );
}

/**
 * Where the first footage that starts strictly after `from` begins, in what the box answered. A
 * range that starts at or before `from` is the footage the moment is in, running on past where
 * the coverage held was cut off: it is not another recording.
 */
export function startAfter(ranges: readonly TimeRange[], from: number): number | null {
  return toSpans(ranges).find((span) => span.startMs > from)?.startMs ?? null;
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

interface Answer {
  key: string;
  /** The start of the next footage, or the start and end of the footage before. */
  next: number | null;
  previous: { start: number; end: number } | null;
}

/**
 * The recordings before and after the moment of the picture (Task 67: the "Next recording" and
 * "Previous recording" buttons and the N and P keys). Read from the coverage the scroller holds;
 * where that has nothing on a side that the box may know of, the box's index is asked once
 * (`footage/next` and `footage/previous`, Task 45). The caller draws again only when the answer
 * changes, not at every tick of the picture.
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
  const { neighbours, askNext, askPrevious } = useSyncExternalStore(time.subscribe, snapshot);

  const [answer, setAnswer] = useState<Answer | null>(null);
  const rolesKey = roles.join(',');
  const key =
    deviceId === null || (askNext === null && askPrevious === null)
      ? null
      : `${deviceId}:${rolesKey}:${String(askNext)}:${String(askPrevious)}`;
  useEffect(() => {
    if (key === null || deviceId === null) return;
    let current = true;
    const asked = rolesKey.split(',').filter((role): role is StreamRole => role !== '');
    const after = async (from: number) => {
      const starts = await Promise.all(
        asked.map((stream) =>
          api.nextFootage(deviceId, { stream, after: new Date(from).toISOString(), count: 2 }).then(
            (ranges) => startAfter(ranges, from),
            () => null,
          ),
        ),
      );
      const found = starts.filter((start): start is number => start !== null);
      return found.length > 0 ? Math.min(...found) : null;
    };
    const before = async (from: number) => {
      const spans = await Promise.all(
        asked.map((stream) =>
          api
            .previousFootage(deviceId, { stream, before: new Date(from).toISOString(), count: 1 })
            .then(
              (ranges) => toSpans(ranges).at(-1) ?? null,
              () => null,
            ),
        ),
      );
      const nearest = spans.filter((span) => span !== null).sort((a, b) => b.endMs - a.endMs)[0];
      return nearest ? { start: nearest.startMs, end: nearest.endMs } : null;
    };
    void Promise.all([
      askNext === null ? null : after(askNext),
      askPrevious === null ? null : before(askPrevious),
    ]).then(([next, previous]) => {
      if (current) setAnswer({ key, next, previous });
    });
    return () => {
      current = false;
    };
  }, [api, askNext, askPrevious, deviceId, key, rolesKey]);

  return useMemo(() => {
    if (neighbours === null) return null;
    if (key === null || answer?.key !== key) return neighbours;
    return {
      ...neighbours,
      next: neighbours.next ?? answer.next,
      ...(neighbours.previous === null && answer.previous
        ? {
            previous: Math.max(answer.previous.start, answer.previous.end - PREVIOUS_LEAD_MS),
            previousEnd: answer.previous.end,
          }
        : {}),
    };
  }, [neighbours, key, answer]);
}
