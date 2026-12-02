/**
 * In the installed app (display-mode standalone) a pinch does not zoom the page (owner,
 * 2026-12-02: on a phone the app zoomed by accident, and its bars and settings no longer fit).
 * iOS ignores `touch-action` for a pinch and zooms with its own gesture events, so the page's
 * default is cancelled here; Chrome on Android is held by `touch-action: pan-x pan-y` on #root
 * (base.css). A place that zooms by itself (the picture's digital zoom, useStageZoom.ts) listens
 * on its own element, gets the gesture first and keeps its pinch. In a browser tab nothing is
 * cancelled: a visitor may need the browser's zoom, and the viewport never forbids it.
 */
const GESTURES = ['gesturestart', 'gesturechange', 'gestureend'] as const;

function installed(): boolean {
  const iosHomeScreen = (navigator as Navigator & { standalone?: boolean }).standalone === true;
  return iosHomeScreen || window.matchMedia('(display-mode: standalone)').matches;
}

/** Starts the guard; returns what stops it. */
export function guardPagePinch(): () => void {
  if (!installed()) return () => undefined;
  const cancel = (event: Event) => {
    event.preventDefault();
  };
  for (const type of GESTURES) document.addEventListener(type, cancel, { passive: false });
  return () => {
    for (const type of GESTURES) document.removeEventListener(type, cancel);
  };
}
