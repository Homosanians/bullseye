/*
 * The maths of the time scroller's gestures, as plain functions: panning the window by
 * dragging the track, the momentum after a flick, the pinch and the Ctrl+wheel zoom, the
 * handle's time on a moving scale and the automatic scrolling at its ends. TimeScroller draws
 * and wires them; nothing here touches the DOM or a clock.
 *
 * Everything is in "along" pixels: the distance down the (standing) scale from its now end.
 */
import {
  ZOOM_SPANS_MS,
  clampLevel,
  clampTop,
  spanAt,
  spanOf,
  timeAt,
  type ScaleView,
} from './timeScale';

/** A pointer that moves no more than this many pixels is a tap, not a drag (a mouse). */
export const TAP_SLOP_MOUSE_PX = 4;
/** A finger shakes more than a mouse does. */
export const TAP_SLOP_TOUCH_PX = 8;

export function tapSlop(pointerType: string): number {
  return pointerType === 'mouse' ? TAP_SLOP_MOUSE_PX : TAP_SLOP_TOUCH_PX;
}

/** Whether a press that has moved `distancePx` is still a tap. */
export function isTap(distancePx: number, pointerType: string): boolean {
  return Math.abs(distancePx) <= tapSlop(pointerType);
}

/** A press this close (along the scale) to the playhead takes the handle. */
export const HANDLE_REACH_MOUSE_PX = 16;
export const HANDLE_REACH_TOUCH_PX = 24;

export function takesHandle(
  pointerAlong: number,
  playheadAlong: number,
  pointerType: string,
): boolean {
  const reach = pointerType === 'mouse' ? HANDLE_REACH_MOUSE_PX : HANDLE_REACH_TOUCH_PX;
  return Math.abs(pointerAlong - playheadAlong) <= reach;
}

/** What the window can show: nothing later than now, and not much before the oldest footage. */
export interface Bounds {
  nowMs: number;
  /** The share of the window that may lie above now: a phone's scale has now a little way down. */
  leadShare?: number;
  /** The start of the oldest footage, or null while it is not known. */
  oldestMs: number | null;
  /** The furthest back when the oldest footage is not known. */
  horizonMs: number;
}

/**
 * The top of the window kept inside the bounds: at most now, and its bottom at most a tenth of
 * the window before the oldest footage ("plus a little").
 */
export function clampWindow(topMs: number, spanMs: number, bounds: Bounds): number {
  const oldest = bounds.oldestMs ?? bounds.nowMs - bounds.horizonMs;
  const lowest = oldest - spanMs / 10 + spanMs;
  return clampTop(Math.max(topMs, lowest), bounds.nowMs + (bounds.leadShare ?? 0) * spanMs);
}

/**
 * The top of the window after the track is dragged from `startAlong` to `along`, the window
 * having had `startTop` at the press: the time under the finger stays under it (1:1).
 */
export function panTop(
  startTop: number,
  startAlong: number,
  along: number,
  view: ScaleView,
  heightPx: number,
  bounds: Bounds,
): number {
  const span = spanOf(view);
  return clampWindow(
    startTop + ((along - startAlong) / Math.max(1, heightPx)) * span,
    span,
    bounds,
  );
}

/** How long the velocity of a flick takes to fall to 1/e of itself. */
export const MOMENTUM_TAU_MS = 325;
/** Below this speed (pixels a second) a release is a stop, and a flick has ended. */
export const MOMENTUM_MIN_PX_PER_S = 30;
/** Samples older than this say nothing of the speed at the release. */
export const VELOCITY_WINDOW_MS = 100;

/** The speed of a finger in the last moments before it lifts. */
export class VelocityTracker {
  private samples: { atMs: number; along: number }[] = [];

  add(atMs: number, along: number): void {
    this.samples.push({ atMs, along });
    while (
      this.samples.length > 2 &&
      atMs - (this.samples[0]?.atMs ?? atMs) > 2 * VELOCITY_WINDOW_MS
    ) {
      this.samples.shift();
    }
  }

  reset(): void {
    this.samples = [];
  }

  /**
   * Pixels a second along the scale at `atMs`, from the samples of the last window; zero when the
   * finger stopped before it lifted (no sample in the window), or when there is one sample only.
   */
  velocity(atMs: number): number {
    const recent = this.samples.filter((sample) => atMs - sample.atMs <= VELOCITY_WINDOW_MS);
    const first = recent[0];
    const last = recent.at(-1);
    if (!first || !last || last.atMs - first.atMs <= 0) return 0;
    return ((last.along - first.along) / (last.atMs - first.atMs)) * 1000;
  }
}

/** The distance a flick of `velocity` (pixels a second) has gone `elapsedMs` after the release. */
export function momentumDistance(velocity: number, elapsedMs: number): number {
  const tau = MOMENTUM_TAU_MS;
  return ((velocity * tau) / 1000) * (1 - Math.exp(-elapsedMs / tau));
}

/** The speed of a flick `elapsedMs` after the release. */
export function momentumSpeed(velocity: number, elapsedMs: number): number {
  return velocity * Math.exp(-elapsedMs / MOMENTUM_TAU_MS);
}

/** Whether a flick at this speed goes on moving. */
export function flickMoves(velocity: number): boolean {
  return Math.abs(velocity) >= MOMENTUM_MIN_PX_PER_S;
}

/**
 * The zoom for a pinch, continuous: the zoom (maybe between two levels) whose span is the start's
 * span by the ratio of the fingers' distances. Moving the fingers apart (`distance` over
 * `startDistance`) shows less time. Between two levels the span is read in log space, as `spanAt`
 * draws it, so the scale follows the fingers without steps; it stays within the list's ends.
 * The zoom settles on a level only once the fingers lift, as the wheel's does.
 */
export function pinchZoom(startZoom: number, startDistance: number, distance: number): number {
  const start = clampLevel(startZoom);
  if (startDistance <= 0 || distance <= 0) return start;
  const wanted = spanAt(start) * (startDistance / distance);
  const last = ZOOM_SPANS_MS.length - 1;
  if (wanted <= ZOOM_SPANS_MS[0]) return 0;
  for (let level = 0; level < last; level++) {
    const low = ZOOM_SPANS_MS[level] ?? wanted;
    const high = ZOOM_SPANS_MS[level + 1] ?? low;
    if (wanted <= high) return level + Math.log(wanted / low) / Math.log(high / low);
  }
  return last;
}

/**
 * The window at zoom level `zoom` that keeps `anchorMs` at `anchorAlong` pixels from the now end:
 * the time under a pinch's centre (or a cursor) stays under it.
 */
export function zoomAround(
  zoom: number,
  anchorMs: number,
  anchorAlong: number,
  heightPx: number,
  bounds: Bounds,
): ScaleView {
  // The zoom may lie between two levels (the wheel's smooth zoom); it is not rounded here.
  const level = clampLevel(zoom);
  const span = spanAt(level);
  const topMs = anchorMs + (anchorAlong / Math.max(1, heightPx)) * span;
  return { zoom: level, topMs: clampWindow(topMs, span, bounds) };
}

/** How long the window glides after a turn of the wheel, slowing down to where it was sent. */
export const WHEEL_GLIDE_MS = 240;

/** The length of the wheel's glide: none for a viewer who asks for reduced motion. */
export function glideMs(reducedMotion: boolean): number {
  return reducedMotion ? 0 : WHEEL_GLIDE_MS;
}

/** A wheel with Ctrl held zooms one level for this many pixels of delta: one notch of a mouse. */
export const WHEEL_ZOOM_LEVEL_PX = 100;

/**
 * Ctrl+wheel (a trackpad's pinch too) as a change of zoom level, continuous: a trackpad's many
 * small deltas zoom gently, a mouse notch one level. Up (a negative delta) is closer. One event
 * never moves more than a level, however big its delta.
 */
export function wheelZoomLevels(deltaPx: number): number {
  if (!Number.isFinite(deltaPx)) return 0;
  return Math.max(-1, Math.min(1, deltaPx / WHEEL_ZOOM_LEVEL_PX));
}

/** Within this many pixels of an end of the track, a held handle scrolls the window. */
export const EDGE_ZONE_PX = 48;
/** The fastest the window scrolls, in pixels of the track a second, at (or past) the very end. */
export const EDGE_MAX_PX_PER_S = 480;

/**
 * Past the end of the track the speed keeps growing with the overshoot: at this many pixels past
 * it the window scrolls at twice the limit of the zone, and the growth is the square of the
 * overshoot, for a pointer dragged far off wanting to go really fast.
 */
export const EDGE_OVERSHOOT_PX = 60;
/** The most the overshoot can ask for, as a multiple of EDGE_MAX_PX_PER_S (about 375 px past the end). */
export const EDGE_OVERSHOOT_MAX_FACTOR = 40;

/**
 * How fast the window scrolls for a handle `distancePx` from the nearest end of the track (a
 * negative distance is past the end): nothing outside the zone, then growing linearly with the
 * closeness up to EDGE_MAX_PX_PER_S at the end, and past the end growing with the square of the
 * overshoot up to a cap.
 */
export function edgeSpeed(distancePx: number): number {
  if (distancePx >= EDGE_ZONE_PX) return 0;
  if (distancePx < 0) {
    const ratio = -distancePx / EDGE_OVERSHOOT_PX;
    return EDGE_MAX_PX_PER_S * Math.min(EDGE_OVERSHOOT_MAX_FACTOR, 1 + ratio * ratio);
  }
  return EDGE_MAX_PX_PER_S * ((EDGE_ZONE_PX - distancePx) / EDGE_ZONE_PX);
}

/**
 * The window's scroll for the pointer at `rawAlong` pixels from the now end of a track
 * `lengthPx` long: positive scrolls toward now (later), negative into the past, in pixels a
 * second. The ends it stops at are the bounds', not this function's.
 */
export function edgeScroll(rawAlong: number, lengthPx: number): number {
  const toNow = edgeSpeed(rawAlong);
  const toPast = edgeSpeed(lengthPx - rawAlong);
  if (toNow > toPast) return toNow;
  return toPast === 0 ? 0 : -toPast;
}

/** The window's top after `elapsedMs` of scrolling at `speed` (pixels a second, positive later). */
export function scrolledTop(
  topMs: number,
  speed: number,
  elapsedMs: number,
  view: ScaleView,
  heightPx: number,
  bounds: Bounds,
): number {
  const span = spanOf(view);
  return clampWindow(
    topMs + ((speed * elapsedMs) / 1000 / Math.max(1, heightPx)) * span,
    span,
    bounds,
  );
}

/**
 * The time the handle is at: the pointer's place on the track, along, with the offset at which
 * the handle was taken (so that it does not jump to the finger), on the window as it is now. The
 * window moves under a held finger, so this is read again at every frame.
 */
export function handleTime(
  pointerAlong: number,
  grabOffset: number,
  view: ScaleView,
  heightPx: number,
): number {
  return timeAt(pointerAlong + grabOffset, view, heightPx);
}
