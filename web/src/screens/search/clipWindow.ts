import type { EventHit } from '../../api/types';
import type { Span } from '../../video/playbackSchedule';
import { postRollOf, preRollOf } from './searchWords';

/*
 * The maths of the event player apart from the screen: the clip window round an event, where a
 * moment sits on the scrub bar, what a key does to the bar, the holes of the recording inside the
 * window, the speeds and what is remembered of them, and the neighbours of a result in the list.
 * All of it is pure, so it is tested alone.
 */

export interface ClipWindow {
  /** The event's start less the camera's pre-roll. */
  fromMs: number;
  /** The event's end plus the post-roll, the post-roll cut at now; for an event still going on, now. */
  toMs: number;
  eventStartMs: number;
  /** Now for an event still going on. */
  eventEndMs: number;
}

/**
 * What the clip player plays: a window of a camera's recording, and a span in it drawn in the
 * accent colour (an event in its pre-roll and post-roll), or none (a case's clip, the window whole).
 */
export interface PlayWindow {
  fromMs: number;
  toMs: number;
  /** Where playback begins; the window's start when left out (a case's clip). */
  startMs?: number;
  span: Span | null;
}

/**
 * Where an event's playback begins: the box's lead-in (`playback.event_lead_in`) before the event,
 * never before the window. The lead-in moves only this; the window is the camera's pre-roll.
 */
export function playStartOf(
  clip: Pick<ClipWindow, 'fromMs' | 'eventStartMs'>,
  leadInMs: number,
): number {
  return Math.max(clip.fromMs, clip.eventStartMs - leadInMs);
}

/** The player's window of an event: the clip window, with the event as its span, played from the lead-in. */
export function playWindowOf(clip: ClipWindow, leadInMs: number): PlayWindow {
  return {
    fromMs: clip.fromMs,
    toMs: clip.toMs,
    startMs: playStartOf(clip, leadInMs),
    span: { startMs: clip.eventStartMs, endMs: clip.eventEndMs },
  };
}

/**
 * The window the player shows of a result: from the pre-roll before the event to the post-roll
 * after it, the post-roll never past now. An event still going on runs up to now, so the window
 * grows. An event that has ended keeps its whole span even if `nowMs` is behind its end.
 */
export function clipWindowOf(
  hit: Pick<EventHit, 'event' | 'preRollMs' | 'postRollMs'>,
  nowMs: number,
): ClipWindow {
  const eventStartMs = Date.parse(hit.event.start);
  const ended = hit.event.end === null ? null : Date.parse(hit.event.end);
  const eventEndMs = Math.max(eventStartMs, ended ?? nowMs);
  const fromMs = eventStartMs - preRollOf(hit);
  const wanted = ended === null ? nowMs : ended + postRollOf(hit);
  // A window of no length cannot be drawn: at least one second.
  const toMs = Math.max(fromMs + 1000, Math.min(wanted, Math.max(nowMs, eventEndMs)));
  return { fromMs, toMs, eventStartMs, eventEndMs };
}

/**
 * Whether the clip window of a result is still to reach its whole length: an event still going
 * on, or one that ended less than its post-roll ago (the post-roll is cut at now until then).
 */
export function clipGrows(hit: Pick<EventHit, 'event' | 'postRollMs'>, nowMs: number): boolean {
  if (hit.event.end === null) return true;
  return nowMs < Date.parse(hit.event.end) + postRollOf(hit);
}

/**
 * The player's position in a clip: from the window's start, never below nought nor past the
 * window's length. The recording plays on past the clip; the readout is the clip's.
 */
export function clipPositionMs(window: Pick<ClipWindow, 'fromMs' | 'toMs'>, ms: number): number {
  return Math.min(window.toMs - window.fromMs, Math.max(0, ms - window.fromMs));
}

/** Where `ms` is along the window, 0 to 1. */
export function fractionOf(window: Pick<ClipWindow, 'fromMs' | 'toMs'>, ms: number): number {
  const length = window.toMs - window.fromMs;
  if (length <= 0) return 0;
  return Math.min(1, Math.max(0, (ms - window.fromMs) / length));
}

/** The moment at `fraction` (clamped to 0 to 1) along the window, to the millisecond. */
export function timeAtFraction(
  window: Pick<ClipWindow, 'fromMs' | 'toMs'>,
  fraction: number,
): number {
  const clamped = Math.min(1, Math.max(0, fraction));
  return Math.round(window.fromMs + clamped * (window.toMs - window.fromMs));
}

export const KEY_STEP_MS = 1000;
export const SHIFT_KEY_STEP_MS = 10_000;

/**
 * Where a key moves the slider: arrows a second, with Shift (or Page Up and Page Down) ten,
 * Home and End to the window's ends. Null for a key the slider does not take.
 */
export function sliderTarget(
  key: string,
  shift: boolean,
  valueMs: number,
  window: Pick<ClipWindow, 'fromMs' | 'toMs'>,
): number | null {
  const step = shift ? SHIFT_KEY_STEP_MS : KEY_STEP_MS;
  const clamp = (ms: number) => Math.min(window.toMs, Math.max(window.fromMs, ms));
  switch (key) {
    case 'ArrowLeft':
    case 'ArrowDown':
      return clamp(valueMs - step);
    case 'ArrowRight':
    case 'ArrowUp':
      return clamp(valueMs + step);
    case 'PageDown':
      return clamp(valueMs - SHIFT_KEY_STEP_MS);
    case 'PageUp':
      return clamp(valueMs + SHIFT_KEY_STEP_MS);
    case 'Home':
      return window.fromMs;
    case 'End':
      return window.toMs;
    default:
      return null;
  }
}

/**
 * The parts of the window with no footage, given the footage (merged spans, oldest first).
 * Null footage (not known yet, or the box did not answer): no holes are drawn.
 */
export function holesIn(
  window: Pick<ClipWindow, 'fromMs' | 'toMs'>,
  footage: readonly Span[] | null,
): Span[] {
  if (footage === null) return [];
  const holes: Span[] = [];
  let at = window.fromMs;
  for (const span of footage) {
    if (span.endMs <= at) continue;
    if (span.startMs >= window.toMs) break;
    if (span.startMs > at) holes.push({ startMs: at, endMs: span.startMs });
    at = Math.max(at, span.endMs);
    if (at >= window.toMs) break;
  }
  if (at < window.toMs) holes.push({ startMs: at, endMs: window.toMs });
  return holes;
}

export const CLIP_SPEEDS = [0.5, 1, 2, 4] as const;
const SPEED_KEY = 'bullseye.search.speed';

/** The speed this browser last played an event at, or 1×. Storage may be missing or full. */
export function readClipSpeed(): number {
  try {
    const stored = Number(window.localStorage.getItem(SPEED_KEY));
    return CLIP_SPEEDS.some((each) => each === stored) ? stored : 1;
  } catch {
    return 1;
  }
}

export function writeClipSpeed(speed: number): void {
  try {
    window.localStorage.setItem(SPEED_KEY, String(speed));
  } catch {
    // Not remembered; it still holds for this visit.
  }
}

/**
 * The results either side of `id` in a list that is newest first: `earlier` is the one below it
 * (older), `later` the one above it (newer). Null at the ends and for an id not in the list.
 */
export function neighboursOf<Hit extends { event: { id: string } }>(
  items: readonly Hit[],
  id: string,
): { earlier: Hit | null; later: Hit | null } {
  const at = items.findIndex((hit) => hit.event.id === id);
  if (at < 0) return { earlier: null, later: null };
  return { earlier: items[at + 1] ?? null, later: at > 0 ? (items[at - 1] ?? null) : null };
}
