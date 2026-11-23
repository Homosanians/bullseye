/*
 * The time scroller of the grid in Playback draws the footage of all the cameras as one track
 * (Task 68): where at least one camera has footage, and, in the shade, the best quality any
 * camera has there. The union is made as one Coverage so that the scroller's own maths draws it.
 */
import type { Coverage, StreamRole, TimeRange } from '../api/types';
import { toSpans, type Span } from '../video/playbackSchedule';
import { mergeSpans } from './scrollerTrack';

/** One camera's coverage with the streams it has. */
export interface CameraCoverage {
  id: string;
  roles: readonly StreamRole[];
  /** False for a camera that records only its sub stream: all its footage is all it should record. */
  mainRecorded?: boolean;
  coverage: Coverage;
}

/** The `deviceId` the loaded coverage of these cameras carries: never the id of a camera. */
export const gridCoverageId = (ids: readonly string[]): string => `*:${ids.join(',')}`;

const toRanges = (spans: readonly Span[]): TimeRange[] =>
  spans.map((span) => ({
    start: new Date(span.startMs).toISOString(),
    end: new Date(span.endMs).toISOString(),
  }));

/**
 * The cameras' coverage as one. The main stream of the union is where some camera has the best
 * footage it keeps (a camera with one stream, or one that records only its sub stream, counts all
 * its footage as that), the sub stream is
 * where some camera has low quality; the scroller shades the first as full and the second,
 * where the first is not, as low. The drops of all cameras are kept.
 */
export function unionCoverage(items: readonly CameraCoverage[]): Coverage {
  const main: Span[] = [];
  const sub: Span[] = [];
  for (const { roles, mainRecorded, coverage } of items) {
    const single = roles.length < 2 || mainRecorded === false;
    for (const stream of coverage.streams) {
      const spans = toSpans(stream.ranges);
      if (single || stream.role === 'main') main.push(...spans);
      else sub.push(...spans);
    }
  }
  return {
    streams: [
      { role: 'main', ranges: toRanges(mergeSpans(main)) },
      { role: 'sub', ranges: toRanges(mergeSpans(sub)) },
    ],
    drops: items.flatMap((item) => item.coverage.drops),
  };
}

/** Whether a camera's coverage has footage of either stream at a moment. */
export function footageAtIn(coverage: Coverage, ms: number): boolean {
  return coverage.streams.some((stream) =>
    toSpans(stream.ranges).some((span) => ms >= span.startMs && ms < span.endMs),
  );
}
