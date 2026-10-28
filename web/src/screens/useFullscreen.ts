import { useEffect, useRef, useState, type RefObject } from 'react';
import { PHONE_UPRIGHT_QUERY } from '../breakpoints';

/** Whether this browser can show an element full screen (not, for one, Safari on an iPhone). */
export function canFullscreen(): boolean {
  // Not there at all in some browsers, whatever the types say.
  return (
    typeof document !== 'undefined' && (document.fullscreenEnabled as boolean | undefined) === true
  );
}

/** A video element as Safari on an iPhone has it: only a video can go full screen there. */
interface WebkitVideo extends HTMLVideoElement {
  webkitEnterFullscreen?: () => void;
  webkitSupportsFullscreen?: boolean;
}

/**
 * The video the one-camera view shows now: the recording in Playback, the front one of the live
 * pair otherwise (livePlayer.ts).
 */
export function shownVideo(figure: HTMLElement | null): WebkitVideo | null {
  if (!figure) return null;
  const selector = figure.dataset.mode === 'playback' ? 'video[aria-label]' : 'video[data-front]';
  return figure.querySelector<WebkitVideo>(selector);
}

/**
 * Whether this browser has a video's own full screen (Safari on an iPhone), for want of the
 * element's: read from the API, so the button is there from the first render.
 */
export function canVideoFullscreen(): boolean {
  return (
    typeof HTMLVideoElement !== 'undefined' && 'webkitEnterFullscreen' in HTMLVideoElement.prototype
  );
}

type Lockable = ScreenOrientation & { lock?: (orientation: string) => Promise<void> };

/** Turns the screen to landscape where the browser lets a page (full screen, a phone); a refusal is fine. */
function lockLandscape(): void {
  const orientation = (typeof screen === 'undefined' ? undefined : screen.orientation) as
    Lockable | undefined;
  if (typeof orientation?.lock !== 'function') return;
  try {
    orientation.lock('landscape').catch(() => undefined);
  } catch {
    // Refused at once: the picture stays as the phone is held.
  }
}

function unlockOrientation(): void {
  try {
    if (typeof screen !== 'undefined')
      (screen.orientation as Partial<ScreenOrientation> | undefined)?.unlock?.();
  } catch {
    // Nothing was locked.
  }
}

/**
 * Full screen for the figure of the one-camera view: whether it is, whether the browser can,
 * and the toggle. Leaving the view leaves full screen too. On a phone it also turns the screen to
 * landscape where the browser allows (a refusal is ignored), and on an iPhone, where only a video
 * goes full screen, it is the shown video's own full screen. The figure carries `data-full` while
 * it is full screen, for the style sheets (the browser's `:fullscreen` is not there for a test).
 */
export function useFullscreen(figure: RefObject<HTMLElement | null>) {
  const [full, setFull] = useState(false);
  /**
   * Asked for on a phone held upright: only there is it the picture alone with
   * the rows over it (`data-full`) and turned to landscape. The tablet and the desktop keep their
   * full screen as it was.
   */
  const phone = useRef(false);

  useEffect(() => {
    const onChange = () => {
      const now =
        document.fullscreenElement != null && document.fullscreenElement === figure.current;
      setFull(now);
      figure.current?.toggleAttribute('data-full', now && phone.current);
      if (now && phone.current) lockLandscape();
      else if (!now && phone.current) unlockOrientation();
    };
    document.addEventListener('fullscreenchange', onChange);
    return () => {
      document.removeEventListener('fullscreenchange', onChange);
    };
  }, [figure]);

  useEffect(() => {
    const element = figure.current;
    return () => {
      element?.removeAttribute('data-full');
      if (document.fullscreenElement != null && document.fullscreenElement === element) {
        document.exitFullscreen().catch(() => undefined);
      }
    };
  }, [figure]);

  const toggle = () => {
    const element = figure.current;
    if (!element) return;
    if (full) {
      document.exitFullscreen().catch(() => undefined);
      return;
    }
    // Read as it is asked for: once locked to landscape the phone is no longer upright.
    phone.current = phoneUpright();
    if (canFullscreen()) {
      element.requestFullscreen().catch(() => undefined);
    } else {
      // An iPhone: the video's own full screen, which the browser leaves by its own Done.
      // Refused (no picture yet, InvalidStateError): nothing happens, the button stays.
      try {
        shownVideo(element)?.webkitEnterFullscreen?.();
      } catch {
        // Asked again on the next press.
      }
    }
  };

  return {
    supported: canFullscreen() || canVideoFullscreen(),
    full,
    toggle,
  };
}

/** Full screen as the one-camera view's figure has it: one hook in `LiveTile`, given to both bars. */
export type FullscreenControl = ReturnType<typeof useFullscreen>;

/** For a bar given its full screen by the tile: its own hook then watches no element. */
export const NO_FIGURE: RefObject<HTMLElement | null> = { current: null };

/** A phone held upright now (`PHONE_UPRIGHT_QUERY`); false where the browser cannot say. */
function phoneUpright(): boolean {
  return typeof window.matchMedia === 'function' && window.matchMedia(PHONE_UPRIGHT_QUERY).matches;
}
