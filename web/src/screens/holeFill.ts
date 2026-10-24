/*
 * Filling holes of the high quality stream from the low quality one in playback (Task 86, spec
 * a project decision). The recorder marks a stall of a second or more as a hole in that stream's own
 * coverage. While high quality plays and the picture reaches such a hole where the low quality
 * stream has footage, the low quality plays over it, and high quality comes back where its
 * footage does. High quality that exists always plays as high quality, whatever it is like.
 */
import type { StreamRole } from '../api/types';
import { hasFootageAt, type Qualities } from './scrollerTrack';

/** A hole that ends sooner than this is not worth the switch: the low quality picture would only just have loaded. */
export const MIN_FILL_MS = 400;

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

/** Whether `ms` is in a hole short enough to be a stall of the camera, which low quality fills. */
export function inStall(q: Qualities, ms: number): boolean {
  const hole = holeAround(q, ms);
  return hole !== null && hole.endMs - hole.startMs <= STALL_MAX_MS;
}

/** Whether the picture at `ms` is worth the switch to low quality: it is in a hole that lasts a while yet. */
export function worthFilling(q: Qualities, ms: number): boolean {
  const end = holeEnd(q, ms);
  return end !== null && end - ms >= MIN_FILL_MS;
}
