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
 * The moment high quality has footage again after `ms`, when `ms` is in a hole of it that low
 * quality has footage over: null when it is not (high quality is there, low quality is not, or the
 * camera has one stream), and Infinity when the coverage held does not reach the end of the hole.
 */
export function holeEnd(q: Qualities, ms: number): number | null {
  if (q.single) return null;
  if (hasFootageAt(q, 'main', ms) || !hasFootageAt(q, 'sub', ms)) return null;
  const next = q.main.find((span) => span.startMs > ms);
  return next === undefined ? Number.POSITIVE_INFINITY : next.startMs;
}

/** Whether the picture at `ms` is worth the switch to low quality: it is in a hole that lasts a while yet. */
export function worthFilling(q: Qualities, ms: number): boolean {
  const end = holeEnd(q, ms);
  return end !== null && end - ms >= MIN_FILL_MS;
}
