import { pageVersionIn } from './api/connection';

/*
 * Each screen but Live is a file of its own, loaded when first opened (screens/areas.ts). Its
 * import fails for one of two reasons:
 * - the tab was left open across an update: the server has a new build and no longer the old
 *   one's files;
 * - Bullseye is out of reach: restarting during a deploy, or a phone off its Wi-Fi.
 * Only the first is mended by a reload. So the shell's error boundary asks the server for its
 * index.html (never cached: ControlApp serves it no-cache, and the service worker keeps nothing).
 * It reloads only when that page names another entry script than the one running, and only once
 * per running build, remembered in the tab's session storage so nothing loops. Out of reach, or
 * the same build, the shell stays and the screen offers Reload: an installed app never reloads
 * into the browser's offline page.
 * A part of a screen (`screens/lazyPart.tsx`) never reloads the page: what is not saved beside it would go.
 */

const TRIED_KEY = 'bullseye:stale-build-reload';

/** How long a reload may take to happen before the screen says it could not be loaded. */
export const RELOAD_GRACE_MS = 3_000;

/** How long the server may take to send its page before it counts as out of reach. */
const READ_TIMEOUT_MS = 5_000;

/** The page itself, so a test can stand in for the reload and the server's answer. */
export const page = {
  reload: () => {
    window.location.reload();
  },
  /** The entry script the server's index.html names now; it rejects when the server is out of reach. */
  readEntry: async (): Promise<string | null> => {
    const answer = await fetch(window.location.pathname, {
      cache: 'no-store',
      signal: AbortSignal.timeout(READ_TIMEOUT_MS),
    });
    return answer.ok ? pageVersionIn(await answer.text()) : null;
  },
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

/** The build this page runs: its module script, named by the bundle's hash. */
function runningEntry(): string {
  return document.querySelector('script[type="module"][src]')?.getAttribute('src') ?? '';
}

/** Whether no reload was tried yet for this build in this tab (false when storage cannot say). */
function mayReload(): boolean {
  try {
    return window.sessionStorage.getItem(TRIED_KEY) !== runningEntry();
  } catch {
    return false;
  }
}

/** Whether the server sends another build than this page runs; false when it cannot be asked. */
export async function newerBuildServed(): Promise<boolean> {
  try {
    const served = await page.readEntry();
    return served !== null && served !== runningEntry();
  } catch {
    return false;
  }
}

/**
 * After a screen's code could not be fetched: reloads the page for the server's newer build, once
 * per running build. True when it asked for the reload; false when a reload would not help.
 */
export async function reloadForNewerBuild(): Promise<boolean> {
  if (!mayReload() || !(await newerBuildServed())) return false;
  try {
    window.sessionStorage.setItem(TRIED_KEY, runningEntry());
  } catch {
    return false;
  }
  page.reload();
  return true;
}

/**
 * The style sheets that did not come, by their link's own word: a link whose sheet is still on its
 * way looks the same from outside. Heard from the page's start, as an `error` does not bubble.
 */
const failedSheets = new WeakSet<HTMLLinkElement>();
document.addEventListener(
  'error',
  ({ target }) => {
    if (target instanceof HTMLLinkElement) failedSheets.add(target);
  },
  true,
);

/**
 * Asks again for each style sheet that did not come, and waits for it. The bundler asks once: the next
 * import of the same code would find the link there and draw the part without its styles. One still
 * on its way is left alone: another part waits for that very link.
 */
export async function loadSheetsAgain(): Promise<void> {
  const links = document.querySelectorAll<HTMLLinkElement>('link[rel="stylesheet"]');
  await Promise.all(
    [...links]
      .filter((link) => failedSheets.has(link))
      .map(
        (link) =>
          new Promise<void>((resolve, reject) => {
            const again = link.cloneNode() as HTMLLinkElement;
            again.addEventListener('load', () => {
              resolve();
            });
            again.addEventListener('error', () => {
              // The words `isChunkLoadError` knows a part's missing code by.
              reject(new Error(`Unable to preload CSS for ${link.href}`));
            });
            link.replaceWith(again);
          }),
      ),
  );
}
