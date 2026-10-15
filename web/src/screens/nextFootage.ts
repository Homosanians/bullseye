import type { ApiClient } from '../api/client';
import type { Coverage, StreamRole } from '../api/types';
import { toSpans } from '../video/playbackSchedule';

const SECOND = 1000;

/** The coverage the timeline holds: of which camera, and the range it was asked for. */
export interface LoadedCoverage {
  deviceId: string;
  fromMs: number;
  toMs: number;
  value: Coverage;
}

function spansOf(coverage: Coverage, role: StreamRole) {
  return toSpans(coverage.streams.find((stream) => stream.role === role)?.ranges ?? []);
}

/**
 * Where the next footage of `role` at or after `afterMs` starts, from the coverage held, when it
 * can say: the span must end more than a second after the moment, as the player needs it, and
 * start inside the range held. Undefined when the coverage held cannot tell: another camera, a
 * moment outside it, or no footage from the moment to its end (the gap runs past it).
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
  return next && next.startMs < loaded.toMs ? Math.max(next.startMs, afterMs) : undefined;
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
