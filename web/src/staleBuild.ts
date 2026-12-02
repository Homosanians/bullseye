/*
 * A tab left open across an update still runs the old build. Each screen but Live is a file of its
 * own, loaded when first opened (screens/areas.ts), and the new build has other files: the old
 * one's import fails. The shell's error boundary takes that failure and reloads the page once, so
 * the server's new index.html (never cached: ControlApp serves it no-cache, and the service worker
 * keeps nothing) brings the new build. The try is remembered for the build the page runs, in the
 * tab's session storage, so a page whose reload did not help (the same build again) never reloads
 * by itself a second time: the screen says it could not be loaded and offers Reload instead.
 */

const TRIED_KEY = 'bullseye:stale-build-reload';

/** How long a reload may take to happen before the screen says it could not be loaded. */
export const RELOAD_GRACE_MS = 3_000;

/** The page itself, so a test can stand in for the reload. */
export const page = {
  reload: () => {
    window.location.reload();
  },
  readEntry: (): Promise<string | null> => Promise.resolve(null),
};

/**
 * Whether the error is a module the browser could not fetch: a lazy screen's file, or a style
 * sheet or a chunk it needs (Vite's preload). Each browser says it in its own words.
 */
export function isChunkLoadError(error: unknown): boolean {
  if (!(error instanceof Error)) return false;
  return /dynamically imported module|Importing a module script failed|Unable to preload CSS/i.test(
    error.message,
  );
}

/** The build this page runs: its module script's name, which carries the bundle's hash. */
function buildId(): string {
  return document.querySelector('script[type="module"][src]')?.getAttribute('src') ?? '';
}

/**
 * Whether a reload may still help: none was tried for this build in this tab. False too when the
 * session storage cannot be read, since a reload could then not be told from the next.
 */
export function mayReload(): boolean {
  try {
    return window.sessionStorage.getItem(TRIED_KEY) !== buildId();
  } catch {
    return false;
  }
}

/** Reloads the page for the new build, once per build: true when it does. */
export function reloadOnce(): boolean {
  if (!mayReload()) return false;
  try {
    window.sessionStorage.setItem(TRIED_KEY, buildId());
  } catch {
    return false;
  }
  page.reload();
  return true;
}
