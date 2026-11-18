import { usePermissions } from '../api/permissions';

/**
 * Where "play from" an event starts: a few seconds before it, so that what led up to it is seen.
 * The box's `playback.event_lead_in` decides it for every user (the same for everyone, 2 s by
 * default since 2026-11-18), given in the session; this is its built-in value, for a box that does not
 * say. Every way into an event's footage uses it (the marks on the scroller, a Detections row, a
 * picture in the strip, the phone's Alerts, a search result); a clip or an export keeps the
 * camera's pre-roll, and a case clip its own saved range.
 */
export const EVENT_LEAD_IN_MS = 2_000;

/** The moment playback of an event starts at: its start, less the lead-in. */
export function playFromMs(startMs: number, leadInMs: number = EVENT_LEAD_IN_MS): number {
  return startMs - leadInMs;
}

/** The lead-in in milliseconds from the signed-in user's session (`me.playback`), the built-in one when it says nothing. */
export function leadInOf(me: { playback?: { eventLeadInSeconds: number } } | null): number {
  const seconds = me?.playback?.eventLeadInSeconds;
  return typeof seconds === 'number' && Number.isFinite(seconds) && seconds >= 0
    ? seconds * 1000
    : EVENT_LEAD_IN_MS;
}

/** The box's event lead-in in milliseconds, as the session carries it to every user. */
export function useEventLeadIn(): number {
  return leadInOf(usePermissions().me);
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
