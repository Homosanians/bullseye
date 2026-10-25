/*
 * Filling holes of the high quality stream from the low quality one in playback (Task 86, spec
 * a project decision). The recorder marks a stall of a second or more as a hole in that stream's own
 * coverage. While high quality plays and the picture reaches such a hole where the low quality
 * stream has footage, the low quality plays over it, and high quality comes back where its
 * footage does. High quality that exists always plays as high quality, whatever it is like.
 */
import type { StreamRole } from '../api/types';
import { hasFootageAt, type Qualities } from './scrollerTrack';

/** A hole shorter than this is not filled: the low quality picture would hardly have loaded, and today's brief hold of the last frame is kept. */
export const MIN_HOLE_MS = 2000;

/** The stream that fills the holes of the one that plays. */
export const FILLER: Record<StreamRole, StreamRole> = { main: 'sub', sub: 'main' };

/** The tooltip and accessible name of the mark on a picture that low quality fills. */
export const FILL_WORDS = 'LQ: HQ has no footage here';

/**
 * A hole of high quality up to this long is a stall of the camera, filled from low quality and
 * marked on the picture. A longer one is a quality that was not kept (retention keeps high quality
 * for less time): the picture says so in words.
 */
export const STALL_MAX_MS = 60_000;

/**
 * The hole of high quality that `ms` is in, when low quality has footage over `ms`: where high
 * quality ended before it (-Infinity when the coverage held shows none) and where it starts again
 * (Infinity when the coverage held does not reach so far). Null when `ms` is in no such hole (high
 * quality is there, low quality is not, or the camera has one stream).
 */
export function holeAround(q: Qualities, ms: number): { startMs: number; endMs: number } | null {
  if (q.single) return null;
  if (hasFootageAt(q, 'main', ms) || !hasFootageAt(q, 'sub', ms)) return null;
  const before = q.main.findLast((span) => span.endMs <= ms);
  const next = q.main.find((span) => span.startMs > ms);
  return {
    startMs: before?.endMs ?? Number.NEGATIVE_INFINITY,
    endMs: next?.startMs ?? Number.POSITIVE_INFINITY,
  };
}

/** The moment high quality has footage again after `ms`, when `ms` is in a hole of it that low quality fills. */
export function holeEnd(q: Qualities, ms: number): number | null {
  return holeAround(q, ms)?.endMs ?? null;
}

/** The length of the hole `ms` is in (Infinity when the coverage held does not show an edge of it), or null. */
export function holeLength(q: Qualities, ms: number): number | null {
  const hole = holeAround(q, ms);
  return hole === null ? null : hole.endMs - hole.startMs;
}

/** Whether the hole at `ms` is long enough to fill from low quality (at least `MIN_HOLE_MS`). */
export function worthFilling(q: Qualities, ms: number): boolean {
  const length = holeLength(q, ms);
  return length !== null && length >= MIN_HOLE_MS;
}

/** Whether `ms` is in a hole short enough to be a stall of the camera (not a quality that was not kept), and long enough to fill. */
export function inStall(q: Qualities, ms: number): boolean {
  const length = holeLength(q, ms);
  return length !== null && length >= MIN_HOLE_MS && length <= STALL_MAX_MS;
}

/** Whether `ms` is in a hole of high quality shorter than `MIN_HOLE_MS`: nothing is switched there. */
export function inBriefHole(q: Qualities, ms: number): boolean {
  const length = holeLength(q, ms);
  return length !== null && length < MIN_HOLE_MS;
}

/** What to play when the player has skipped over `[fromMs, toMs)` of the quality it was playing. */
export interface SkipFill {
  /** Where the other quality starts: where the player stopped. */
  atMs: number;
  /** Where the quality wanted plays again: the footage the player jumped to. The other quality stays until then. */
  untilMs: number;
  /** A stall of the camera (marked on the picture), not a quality that was not kept (told in words). */
  stall: boolean;
}

/**
 * The player of `wanted` jumped over `[fromMs, toMs)`, as it does when the footage in its buffer
 * stops and more lies later. The other quality plays that stretch where it has footage at the
 * place the player stopped. The coverage may say the wanted quality has footage there too (the
 * player stopped before its recorded end: the last pictures of a segment cannot be played); then
 * a jump of at least `MIN_HOLE_MS` is still filled, and the picture is marked as a stall. Null
 * when the player should do what it did (jump), because the other quality has nothing there.
 */
export function skipFill(
  q: Qualities,
  wanted: StreamRole,
  fromMs: number,
  toMs: number,
): SkipFill | null {
  if (q.single || toMs <= fromMs) return null;
  if (!hasFootageAt(q, FILLER[wanted], fromMs)) return null;
  // Spans of one stream never abut: the box joins ranges closer than a second, and a hole is cut
  // out wider than that, so the span holding `fromMs` ends at the hole.
  const own = wanted === 'main' ? q.main : q.sub;
  const holding = own.find((span) => span.startMs <= fromMs && fromMs < span.endMs);
  if (holding !== undefined) {
    // The coverage has footage where the player stopped: the hole is what lies past its end, not
    // the frozen tail before it.
    const length = toMs - Math.min(holding.endMs, toMs);
    if (length < MIN_HOLE_MS) return null;
    return { atMs: fromMs, untilMs: toMs, stall: wanted === 'main' && length <= STALL_MAX_MS };
  }
  return { atMs: fromMs, untilMs: toMs, stall: wanted === 'main' && inStall(q, fromMs) };
}
