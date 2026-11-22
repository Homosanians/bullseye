import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError } from '../../api/client';
import { useApi } from '../../api/context';
import type { ReindexJob } from '../../api/types';

/** How often the runs are read while one is waiting or running (the re-index card's pace). */
const POLL_MS = 5000;

const going = (run: ReindexJob) => run.state === 'queued' || run.state === 'running';

/**
 * A module's reindex of all its kept footage that is still to finish: a run over every camera
 * (`camera` null), queued or running, the newest. What a model switch queues.
 */
export function activeReindex(runs: readonly ReindexJob[], module: string): ReindexJob | null {
  return runs.find((run) => run.module === module && run.camera === null && going(run)) ?? null;
}

/** How far a run has gone, as a whole percent: its tracks settled (read, gone, unchanged or failed) of its total. */
export function reindexPercent(run: ReindexJob): number {
  if (run.objectsTotal === 0) return 0;
  const settled = run.objectsDone + run.footageGone + run.objectsUnchanged + run.objectsFailed;
  return Math.min(100, Math.floor((settled * 100) / run.objectsTotal));
}

/**
 * The reindex runs, read now and every few seconds while one is going. A user who may not read
 * them (they are an administrator's) gets none, and nothing more is asked.
 */
export function useReindexRuns(): { runs: readonly ReindexJob[]; refresh: () => void } {
  const api = useApi();
  const [runs, setRuns] = useState<readonly ReindexJob[]>([]);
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
    api.listReindex().then(
      (next) => {
        if (live.current) setRuns(next);
      },
      (error: unknown) => {
        if (error instanceof ApiError && (error.status === 401 || error.status === 403)) {
          refused.current = true;
        }
      },
    );
  }, [api]);
  useEffect(() => {
    refresh();
  }, [refresh]);
  const anyGoing = runs.some(going);
  useEffect(() => {
    if (!anyGoing) return;
    const timer = setInterval(() => {
      if (document.visibilityState !== 'hidden') refresh();
    }, POLL_MS);
    return () => {
      clearInterval(timer);
    };
  }, [anyGoing, refresh]);
  return { runs, refresh };
}
