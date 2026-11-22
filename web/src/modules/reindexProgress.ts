import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import type { ReindexJob, ReindexStale } from '../api/types';

/*
 * A module's reindex as the core and the modules read it (a set switch reindexes
 * the module's older footage): its runs still going, how far they have gone, and its stale hours.
 * Shared by the model library and a module's own screens; an administrator's routes, so a user who
 * may not read them gets nothing here (a module's own answer says what it may).
 */

/** How often the runs are read while one is waiting or running (the re-index card's pace). */
const POLL_MS = 5000;

const going = (run: ReindexJob) => run.state === 'queued' || run.state === 'running';

/** A module's runs still to finish, queued or running: a switch queues one per camera. */
export function activeReindex(runs: readonly ReindexJob[], module: string): ReindexJob[] {
  return runs.filter((run) => run.module === module && going(run));
}

/** How far runs have gone together, as a whole percent: their tracks settled (read, gone, unchanged or failed) of their total. */
export function reindexPercent(runs: readonly ReindexJob[]): number {
  const total = runs.reduce((sum, run) => sum + run.objectsTotal, 0);
  if (total === 0) return 0;
  const settled = runs.reduce(
    (sum, run) =>
      sum + run.objectsDone + run.footageGone + run.objectsUnchanged + run.objectsFailed,
    0,
  );
  return Math.min(100, Math.floor((settled * 100) / total));
}

/** The hours of a module that hold reads of another model than the one it uses now. */
export function staleHours(stale: readonly ReindexStale[], module: string): number {
  return stale.find((one) => one.module === module)?.hours ?? 0;
}

const refusedBy = (error: unknown) =>
  error instanceof ApiError && (error.status === 401 || error.status === 403);

/**
 * The reindex runs, read now and every few seconds while one is going, and, with `stale`, the stale
 * hours, read again whenever a run ends. A user who may not read them gets none, and nothing more
 * is asked.
 */
export function useReindexState({ stale: withStale = false } = {}): {
  runs: readonly ReindexJob[];
  stale: readonly ReindexStale[];
  refresh: () => void;
} {
  const api = useApi();
  const [runs, setRuns] = useState<readonly ReindexJob[]>([]);
  const [stale, setStale] = useState<readonly ReindexStale[]>([]);
  const refused = useRef(false);
  const live = useRef(true);
  useEffect(() => {
    live.current = true;
    return () => {
      live.current = false;
    };
  }, []);
  const refresh = useCallback(() => {
    if (refused.current) return;
    const fail = (error: unknown) => {
      if (refusedBy(error)) refused.current = true;
    };
    api.listReindex().then((next) => {
      if (live.current) setRuns(next);
    }, fail);
    if (withStale) {
      api.getReindexStale().then((next) => {
        if (live.current) setStale(next);
      }, fail);
    }
  }, [api, withStale]);
  useEffect(() => {
    refresh();
  }, [refresh]);
  const anyGoing = runs.some(going);
  const hadGoing = useRef(false);
  useEffect(() => {
    // A run ended: its hours are read again, so the stale count moved.
    if (hadGoing.current && !anyGoing) refresh();
    hadGoing.current = anyGoing;
  }, [anyGoing, refresh]);
  useEffect(() => {
    if (!anyGoing) return;
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, POLL_MS);
    return () => {
      clearInterval(timer);
    };
  }, [anyGoing, refresh]);
  return { runs, stale, refresh };
}
