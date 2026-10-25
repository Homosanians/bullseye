/*
 * Knowing when a video element has shown a picture of its new source. Used to keep the last
 * frame of the old source on screen (a canvas the tile paints, or the old element itself) until
 * the new source has a frame of its own, so that a switch of stream never passes through the
 * tile's background (the owner's report of 2026-10-25: grey between two videos).
 *
 * `requestVideoFrameCallback` says it exactly where the browser has it. Chrome often presents a
 * paused, seeked frame without a frame callback, and some browsers have none, so `seeked`,
 * `loadeddata`, `playing` and `timeupdate` count too, when the element has a decoded frame at the time
 * (`readyState` of HAVE_CURRENT_DATA or more). The wait has no end of its own: a frame that is
 * slow is said to be (`onSlow`, once) and the old frame stays; the owner of the wait gives up
 * when its stream stops or fails.
 */

/** A new frame later than this is slow: the old frame stays and the picture says it is catching up. */
export const FIRST_FRAME_SLOW_MS = 3000;

/** The part of a video element the wait needs. */
export interface FrameSource {
  readonly readyState: number;
  addEventListener(type: string, listener: () => void): void;
  removeEventListener(type: string, listener: () => void): void;
  requestVideoFrameCallback?(callback: () => void): number;
  cancelVideoFrameCallback?(handle: number): void;
}

const HAVE_CURRENT_DATA = 2;
const EVENTS = ['seeked', 'loadeddata', 'playing', 'timeupdate'] as const;

/**
 * Runs `done` once, when `video` has presented a frame from now on. `onSlow` runs once if that
 * takes `slowMs`; the wait goes on. Returns a function that gives up without running either.
 */
export function onNextFrame(
  video: FrameSource,
  done: () => void,
  onSlow?: () => void,
  slowMs: number = FIRST_FRAME_SLOW_MS,
): () => void {
  let over = false;
  let handle: number | null = null;
  function cancel() {
    over = true;
    clearTimeout(timer);
    for (const type of EVENTS) video.removeEventListener(type, onEvent);
    if (handle !== null) video.cancelVideoFrameCallback?.(handle);
  }
  function finish() {
    if (over) return;
    cancel();
    done();
  }
  function onEvent() {
    if (video.readyState >= HAVE_CURRENT_DATA) finish();
  }
  const timer = setTimeout(() => {
    if (!over) onSlow?.();
  }, slowMs);
  for (const type of EVENTS) video.addEventListener(type, onEvent);
  if (typeof video.requestVideoFrameCallback === 'function') {
    handle = video.requestVideoFrameCallback(finish);
  }
  return cancel;
}
