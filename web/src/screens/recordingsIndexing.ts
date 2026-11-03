import { useCallback, useEffect, useState } from 'react';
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

export interface RecordingsIndexing {
  /** The note to show, or null when the recordings are whole (or nothing said otherwise yet). */
  note: string | null;
  /** A list of segments came: its flag says whether the note shows. */
  heard: (found: SegmentList) => void;
  /** The box answered 503 recordings-indexing: the note shows, as for a flagged list. */
  refused: () => void;
}

/**
 * Whether the recorder's list of segments may be incomplete because its index is still being
 * rebuilt after a restart. While it may be, the note shows and the list is asked for again every
 * `INDEXING_RECHECK_MS` until an answer is whole; then the note goes.
 */
export function useRecordingsIndexing(
  api: Pick<ApiClient, 'listSegments'>,
  deviceId: string | null,
  role: StreamRole,
): RecordingsIndexing {
  // The camera whose list may be incomplete: what was said of one does not hold for another.
  const [incompleteOf, setIncompleteOf] = useState<string | null>(null);
  const indexing = deviceId !== null && incompleteOf === deviceId;
  const setIndexing = useCallback(
    (on: boolean) => {
      setIncompleteOf(on ? deviceId : null);
    },
    [deviceId],
  );

  const heard = useCallback(
    (found: SegmentList) => {
      setIndexing(found.indexIncomplete === true);
    },
    [setIndexing],
  );
  const refused = useCallback(() => {
    setIndexing(true);
  }, [setIndexing]);

  useEffect(() => {
    if (deviceId === null || incompleteOf !== deviceId) return;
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
            if (current) setIndexing(found.indexIncomplete === true);
          },
          // Still indexing, or a call that failed: asked again at the next tick.
          () => undefined,
        );
    }, INDEXING_RECHECK_MS);
    return () => {
      current = false;
      clearInterval(timer);
    };
  }, [api, deviceId, role, incompleteOf, setIndexing]);

  return { note: indexing ? INDEXING_NOTE : null, heard, refused };
}
