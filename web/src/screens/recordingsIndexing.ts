import { useEffect, useSyncExternalStore } from 'react';
import { ApiError, type ApiClient } from '../api/client';
import { PROBLEM_RECORDINGS_INDEXING, type SegmentList, type StreamRole } from '../api/types';

/** Said in Playback while the recorder is still indexing its recordings after a restart. */
export const INDEXING_NOTE =
  'Recordings are still being indexed after a restart; older footage appears as it is found.';

/** How often the list is asked for again while it may be incomplete. */
export const INDEXING_RECHECK_MS = 12_000;

/** What is asked on a re-ask: the last minute, enough for the flag and cheap for the index. */
const RECHECK_SPAN_MS = 60_000;

/** A 503 that says the recorder answers and is still indexing, not that it does not answer. */
export function isIndexingProblem(error: unknown): boolean {
  return error instanceof ApiError && error.problem.type === PROBLEM_RECORDINGS_INDEXING;
}

/*
 * The recorder's index is one for the whole box: while it is rebuilt after a restart every list of
 * segments may be incomplete, whichever camera it is of. So this is one state for the page, told by
 * every player that lists segments, and read by the note and by the timeline's coverage.
 */
interface IndexingState {
  incomplete: boolean;
  /** Grows at each re-ask and when the index turns whole: the timeline reloads its coverage. */
  generation: number;
}

let state: IndexingState = { incomplete: false, generation: 0 };
const listeners = new Set<() => void>();

function publish(next: IndexingState) {
  state = next;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

const read = () => state;

/** A list of segments came: its flag says whether the recordings are still being indexed. */
export function heardSegments(found: SegmentList): void {
  const incomplete = found.indexIncomplete === true;
  if (incomplete === state.incomplete) return;
  // Whole now: what the timeline drew while the index was filling is asked for once more.
  publish({ incomplete, generation: state.generation + 1 });
}

/** The box answered 503 recordings-indexing: as a flagged list. */
export function indexingRefused(): void {
  if (!state.incomplete) publish({ incomplete: true, generation: state.generation + 1 });
}

/** For tests: back to "nothing said". */
export function resetRecordingsIndexing(): void {
  publish({ incomplete: false, generation: 0 });
}

/** The note to show (null when the recordings are whole), and the coverage generation. */
export function useRecordingsIndexing(): { note: string | null; generation: number } {
  const current = useSyncExternalStore(subscribe, read, read);
  return { note: current.incomplete ? INDEXING_NOTE : null, generation: current.generation };
}

/**
 * While the recordings may be incomplete, asks one camera's list again every
 * `INDEXING_RECHECK_MS` until an answer is whole. Each re-ask also has the timeline ask for its
 * coverage again, so that older footage appears as the index finds it.
 */
export function useIndexingRecheck(
  api: Pick<ApiClient, 'listSegments'>,
  deviceId: string | null,
  role: StreamRole,
): void {
  const { note } = useRecordingsIndexing();
  const incomplete = note !== null;
  useEffect(() => {
    if (!incomplete || deviceId === null) return;
    let current = true;
    const timer = setInterval(() => {
      const now = Date.now();
      api
        .listSegments(deviceId, {
          stream: role,
          from: new Date(now - RECHECK_SPAN_MS).toISOString(),
          to: new Date(now).toISOString(),
        })
        .then(
          (found) => {
            if (!current) return;
            if (found.indexIncomplete === true) {
              publish({ incomplete: true, generation: state.generation + 1 });
            } else {
              heardSegments(found);
            }
          },
          // Still indexing, or a call that failed: asked again at the next tick.
          () => undefined,
        );
    }, INDEXING_RECHECK_MS);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [api, deviceId, role, incomplete]);
}
