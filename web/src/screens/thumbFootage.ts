/*
 * Which cameras have footage near the moment the large view plays (Task 84), for the thumbnails
 * beside it: a thumbnail whose camera has none says "No recording" instead of asking its player
 * to skip ahead and being pulled back. One window of coverage around the last pick is held per
 * camera; outside it the answer is unknown (null) and the player decides.
 */
import { useCallback, useEffect, useRef } from 'react';
import { useApi } from '../api/context';
import type { Coverage } from '../api/types';
import { footageAtIn } from './gridCoverage';

/** The window held on each side of the moment picked. */
export const THUMB_COVERAGE_SIDE_MS = 3 * 60 * 60_000;
/** Moments this near now are unknown: footage recorded since the window was read is not in it. */
const NEAR_NOW_MS = 2 * 60_000;
/** At most this many cameras are asked at once. */
const CONCURRENCY = 4;

interface Held {
  fromMs: number;
  toMs: number;
  value: Coverage;
}

export function useThumbFootage(
  deviceIds: readonly string[],
  anchorMs: number | null,
  enabled: boolean,
): (deviceId: string, atMs: number) => boolean | null {
  const api = useApi();
  const held = useRef(new Map<string, Held>());
  const key = deviceIds.join('\n');
  useEffect(() => {
    if (!enabled || anchorMs === null) return;
    const fromMs = anchorMs - THUMB_COVERAGE_SIDE_MS;
    const toMs = Math.min(anchorMs + THUMB_COVERAGE_SIDE_MS, Date.now());
    const wanted = (key === '' ? [] : key.split('\n')).filter((id) => {
      const have = held.current.get(id);
      return !(have && have.fromMs <= anchorMs && have.toMs > anchorMs);
    });
    const run: { on: boolean } = { on: true };
    let next = 0;
    const worker = async () => {
      while (run.on && next < wanted.length) {
        const id = wanted[next] as string;
        next += 1;
        try {
          const value = await api.getCoverage(id, {
            from: new Date(fromMs).toISOString(),
            to: new Date(toMs).toISOString(),
          });
          if (run.on as boolean) held.current.set(id, { fromMs, toMs, value });
        } catch {
          // Unknown: the player decides.
        }
      }
    };
    void Promise.all(Array.from({ length: Math.min(CONCURRENCY, wanted.length) }, worker));
    return () => {
      run.on = false;
    };
  }, [api, key, anchorMs, enabled]);
  return useCallback((deviceId: string, atMs: number) => {
    if (atMs >= Date.now() - NEAR_NOW_MS) return null;
    const have = held.current.get(deviceId);
    if (!have || atMs < have.fromMs || atMs >= have.toMs) return null;
    return footageAtIn(have.value, atMs);
  }, []);
}
