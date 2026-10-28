/**
 * Where "play from" an event starts: a few seconds before it, so that what led up to it is seen,
 * as another recorder does. One constant for every way into an event's footage (the marks on the
 * scroller, the search results); a case clip starts at its own saved range, not here.
 */
export const EVENT_LEAD_IN_MS = 5_000;

/**
 * The moment playback of an event starts at: its start, less the lead-in: the camera's effective
 * `events.pre_roll` where it is known, the built-in 5 s otherwise.
 */
export function playFromMs(startMs: number, leadInMs: number = EVENT_LEAD_IN_MS): number {
  return startMs - leadInMs;
}

/** A camera clock further off than this is said beside its events (the box's drift limit). */
const SKEW_SAID_MS = 5_000;

/**
 * "Camera clock is 12 s ahead: …" for a camera whose clock is far off the box's, or null. Its
 * events are dated by its stamp less the offset the box measured, so they are on the box's time,
 * and the picture's own overlay may differ from them by that much.
 */
export function skewWords(offsetMs: number | null): string | null {
  if (offsetMs === null || Math.abs(offsetMs) <= SKEW_SAID_MS) return null;
  const seconds = Math.round(Math.abs(offsetMs) / 1000);
  const way = offsetMs > 0 ? 'ahead' : 'behind';
  return `Camera clock is ${String(seconds)} s ${way}: the times here are the server's.`;
}
