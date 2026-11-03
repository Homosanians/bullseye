import type { ApiClient } from '../api/client';
import type { Coverage, StreamRole } from '../api/types';
import { toSpans } from '../video/playbackSchedule';
import { WINDOW_MS } from '../video/recordedPlayer';

const SECOND = 1000;

/** The coverage the timeline holds: of which camera, and the range it was asked for. */
export interface LoadedCoverage {
  deviceId: string;
  fromMs: number;
  toMs: number;
  value: Coverage;
  /** When the box was asked: what it said ends near then for a stream that was recording (`liveEdge.ts`). */
  askedMs?: number;
  /** The grid's union of the cameras (`gridCoverageId`): each camera's own coverage, for its tile. */
  each?: readonly LoadedCoverage[];
}

function spansOf(coverage: Coverage, role: StreamRole) {
  return toSpans(coverage.streams.find((stream) => stream.role === role)?.ranges ?? []);
}

/**
 * Where the next footage of `role` after `afterMs` starts, from the coverage held, when it can
 * say: a span that starts past the player's listing window from the moment, inside the range
 * held. Undefined when the coverage held cannot tell: another camera, a moment outside it, no
 * footage from the moment to its end (the gap runs past it), or a span over the moment or inside
 * the window. The player asks only where its own listing of [moment, moment + WINDOW_MS) just
 * found nothing, so a held span there is out of date (retention removed it after the timeline
 * was drawn), and the box is asked. A held span past the window can be out of date too: the
 * player then finds it unlisted and asks once more from there, which this sends to the box.
 */
export function nextInLoaded(
  loaded: LoadedCoverage | null,
  deviceId: string,
  role: StreamRole,
  afterMs: number,
): number | undefined {
  if (loaded?.deviceId !== deviceId || afterMs < loaded.fromMs || afterMs >= loaded.toMs) {
    return undefined;
  }
  const next = spansOf(loaded.value, role).find((span) => span.endMs > afterMs + SECOND);
  return next && next.startMs >= afterMs + WINDOW_MS && next.startMs < loaded.toMs
    ? next.startMs
    : undefined;
}

/**
 * The player's `nextFootage` for one camera and stream: the coverage the
 * timeline holds first, so that a jump inside it asks the box nothing; past it, one search of the
 * box's index (`footage/next`), however far back the moment is. Null when there is no footage after.
 */
export function nextFootageOf(
  api: ApiClient,
  deviceId: string,
  role: StreamRole,
  held: () => LoadedCoverage | null,
): (afterMs: number) => Promise<number | null> {
  return async (afterMs) => {
    const inside = nextInLoaded(held(), deviceId, role, afterMs);
    if (inside !== undefined) return inside;
    // Two ranges: one that ends within the second after the moment does not count.
    const ranges = await api.nextFootage(deviceId, {
      stream: role,
      after: new Date(afterMs).toISOString(),
      count: 2,
    });
    const next = toSpans(ranges).find((span) => span.endMs > afterMs + SECOND);
    return next ? Math.max(next.startMs, afterMs) : null;
  };
}
