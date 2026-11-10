import { useEffect, type RefObject } from 'react';
import type { PictureHold } from './playback';
import { holdFrame, type HeldFrame } from './StageControls';

/**
 * Keeps the last frame of a recording on a canvas over its video while the player changes source
 * (a preview that fetches another file, a seek outside the buffer, a quality chosen, a hole filled
 * from the other quality and back): the video loses its picture with its source, and without the
 * copy its own background shows until the new source has a frame (the owner's grey flash). The
 * player tells the hold before the source goes; the frame is written to the canvas then, not
 * through a render, which would come too late. Let go of, it fades out over the new picture (the
 * canvas's CSS transition) and its memory is freed after the fade. One for every recorded picture:
 * the Playback tile and the event player.
 *
 * `canvas` is the hold's element, `source` the video it copies; `made` is whether the canvas is in
 * the page, so that the hold is followed again once it is.
 */
export function usePictureHold(
  canvas: RefObject<HTMLCanvasElement | null>,
  hold: PictureHold,
  source: RefObject<HTMLVideoElement | null>,
  made = true,
): void {
  useEffect(() => {
    const element = canvas.current;
    if (!element) return;
    let shrink: ReturnType<typeof setTimeout> | undefined;
    /** The copy is let go of: no memory is kept for a frame no one sees. */
    const empty = () => {
      element.width = 0;
      element.height = 0;
    };
    const show = (on: boolean, discard = false, from?: HTMLImageElement | HeldFrame) => {
      clearTimeout(shrink);
      if (on) {
        // Held already: the copy stays. A second switch before the first has a frame finds an
        // empty video, and copying that would drop the hold. `from`: the keyframe shown at 32×
        // and above, which is the picture on screen then, not the video's.
        if (element.hasAttribute('data-held') || holdFrame(from ?? source.current, element, true)) {
          element.dataset.held = '';
        } else {
          delete element.dataset.held;
        }
        return;
      }
      delete element.dataset.held;
      if (discard) {
        empty();
        return;
      }
      // Let go once the fade over the new picture has ended (none with reduced motion).
      const fade = Math.max(
        0,
        ...getComputedStyle(element)
          .transitionDuration.split(',')
          .map((time) => parseFloat(time) * (time.includes('ms') ? 1 : 1000) || 0),
      );
      shrink = setTimeout(() => {
        if (!element.hasAttribute('data-held')) empty();
      }, fade);
    };
    show(hold.on);
    const unsubscribe = hold.subscribe(show);
    return () => {
      clearTimeout(shrink);
      unsubscribe();
    };
  }, [canvas, hold, source, made]);
}
