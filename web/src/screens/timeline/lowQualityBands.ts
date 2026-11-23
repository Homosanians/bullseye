import { subtract } from '../../video/playbackSchedule';

/** A stretch of the timeline, half-open, in milliseconds. */
export interface Range {
  startMs: number;
  endMs: number;
}

/**
 * Where the timeline marks "Low quality only": the sub stream has footage and the main stream has
 * none. Nothing when the main stream is not recorded (`recording.streams` is sub): its sub stream
 * is all the camera records, so no stretch of it is missing anything. The track draws these
 * stretches in its muted shade (`shadeSpans`), and a pointer resting on one is told "Low quality
 * only" (`describeTrackAt`).
 */
export function lowQualityBands(
  main: readonly Range[],
  sub: readonly Range[],
  mainRecorded: boolean,
): Range[] {
  if (!mainRecorded) return [];
  return subtract(sub, main);
}
