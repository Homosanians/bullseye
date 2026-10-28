import { useEffect, useState, type RefObject } from 'react';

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

/** Whether the video's own full screen is there (Safari on an iPhone), for want of the element's. */
function canVideoFullscreen(figure: HTMLElement | null): boolean {
  const video = figure?.querySelector<WebkitVideo>('video') ?? null;
  return typeof video?.webkitEnterFullscreen === 'function';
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

  useEffect(() => {
    const onChange = () => {
      const now =
        document.fullscreenElement != null && document.fullscreenElement === figure.current;
      setFull(now);
      figure.current?.toggleAttribute('data-full', now);
      if (now) lockLandscape();
      else unlockOrientation();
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
    } else if (canFullscreen()) {
      element.requestFullscreen().catch(() => undefined);
    } else {
      // An iPhone: the video's own full screen, which the browser leaves by its own Done.
      shownVideo(element)?.webkitEnterFullscreen?.();
    }
  };

  return {
    supported: canFullscreen() || canVideoFullscreen(figure.current),
    full,
    toggle,
  };
}

/** Full screen as the one-camera view's figure has it: one hook in `LiveTile`, given to both bars. */
export type FullscreenControl = ReturnType<typeof useFullscreen>;

/** For a bar given its full screen by the tile: its own hook then watches no element. */
export const NO_FIGURE: RefObject<HTMLElement | null> = { current: null };
