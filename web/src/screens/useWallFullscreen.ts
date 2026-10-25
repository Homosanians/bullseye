import { useEffect, useState, useSyncExternalStore, type RefObject } from 'react';
import { canFullscreen } from './useFullscreen';

function subscribe(onChange: () => void) {
  document.addEventListener('fullscreenchange', onChange);
  return () => {
    document.removeEventListener('fullscreenchange', onChange);
  };
}

interface KeyboardLock {
  lock?: (keys: string[]) => Promise<void>;
  unlock?: () => void;
}

export interface FullscreenControl {
  /** The browser can show an element full screen (iPhone Safari cannot). */
  supported: boolean;
  /** `element` is the one on the full screen now. */
  active: boolean;
  /** `onRefused` runs when the browser does not go full screen (no gesture, a policy). */
  enter: (onRefused?: () => void) => void;
  exit: () => void;
  toggle: (onRefused?: () => void) => void;
}

/**
 * Shows `element` full screen through the browser's Fullscreen API, and tells when it is.
 * While it is, the screen is kept awake where the browser has a Wake Lock (a wall screen must not
 * sleep); a browser without one, or one that refuses, is left alone. `holdEscape` asks for the
 * Escape key to be delivered to the page instead of leaving full screen (the Keyboard Lock API,
 * Chromium only: holding Escape still leaves). Where the browser has no such lock, the first
 * Escape leaves full screen and the page never sees it.
 */
export function useWallFullscreen(
  element: RefObject<HTMLElement | null>,
  holdEscape = false,
): FullscreenControl {
  const supported = canFullscreen();
  const active = useSyncExternalStore(
    subscribe,
    // The wall or anything in it (a video figure's own full screen) keeps the wall on.
    () =>
      element.current !== null &&
      document.fullscreenElement !== null &&
      element.current.contains(document.fullscreenElement),
  );

  const enter = (onRefused?: () => void) => {
    const target = element.current;
    if (!target || typeof target.requestFullscreen !== 'function') {
      onRefused?.();
      return;
    }
    // A refusal (no user gesture, a policy) leaves the page as it was.
    void Promise.resolve(target.requestFullscreen()).catch(() => {
      onRefused?.();
    });
  };
  const exit = () => {
    if (element.current !== null && element.current.contains(document.fullscreenElement)) {
      void Promise.resolve(document.exitFullscreen()).catch(() => undefined);
    }
  };
  const toggle = (onRefused?: () => void) => {
    if (element.current !== null && element.current.contains(document.fullscreenElement)) exit();
    else enter(onRefused);
  };

  // Leaving the screen while on full screen takes the full screen with it.
  useEffect(() => {
    const target = element;
    return () => {
      if (target.current !== null && target.current.contains(document.fullscreenElement)) {
        void Promise.resolve(document.exitFullscreen()).catch(() => undefined);
      }
    };
  }, [element]);

  // The screen stays awake. A hidden tab loses the lock; it is asked for again on return.
  useEffect(() => {
    if (!active || !('wakeLock' in navigator)) return;
    let current = true;
    let sentinel: WakeLockSentinel | null = null;
    const acquire = () => {
      if (document.visibilityState === 'hidden') return;
      // Still held: nothing to ask for. A lock the browser let go (a hidden tab) is replaced.
      if (sentinel !== null && !sentinel.released) return;
      navigator.wakeLock.request('screen').then(
        (made) => {
          if (!current || (sentinel !== null && !sentinel.released)) {
            void made.release().catch(() => undefined);
          } else {
            sentinel = made;
          }
        },
        () => undefined,
      );
    };
    acquire();
    document.addEventListener('visibilitychange', acquire);
    return () => {
      current = false;
      document.removeEventListener('visibilitychange', acquire);
      void sentinel?.release().catch(() => undefined);
    };
  }, [active]);

  useEffect(() => {
    if (!active || !holdEscape) return;
    const keyboard = (navigator as Navigator & { keyboard?: KeyboardLock }).keyboard;
    if (typeof keyboard?.lock !== 'function') return;
    try {
      keyboard.lock(['Escape']).catch(() => undefined);
    } catch {
      // A browser that throws instead of refusing is left as it is.
    }
    return () => {
      keyboard.unlock?.();
    };
  }, [active, holdEscape]);

  return { supported, active, enter, exit, toggle };
}

/** The size of `element`'s box while `enabled`, kept up to date; null before it is measured. */
export function useBoxSize(
  element: RefObject<HTMLElement | null>,
  enabled: boolean,
): { width: number; height: number } | null {
  const [size, setSize] = useState<{ width: number; height: number } | null>(null);
  useEffect(() => {
    const target = element.current;
    if (!enabled || !target) return;
    const measure = () => {
      const next = { width: target.clientWidth, height: target.clientHeight };
      setSize((last) =>
        last && last.width === next.width && last.height === next.height ? last : next,
      );
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(target);
    return () => {
      observer.disconnect();
    };
  }, [element, enabled]);
  return enabled ? size : null;
}
