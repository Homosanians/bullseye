/**
 * The app's one guard on leaving a page: a screen with unsaved changes registers a function that
 * is asked before each change of the address and may refuse it (and ask the person first).
 *
 * The routes are the hash, and the shell renders the new route as soon as the hash changes, so
 * the guard acts on `hashchange` before the shell sees it: this listener is registered when this
 * module loads, before the shell subscribes (App imports it), and it stops the event and puts the
 * address back when the guard refuses. Back and forward go the same way. Leaving the app (closing
 * the tab, reloading) is asked by the browser through `beforeunload` while a guard is set.
 */

export interface Route {
  /** The first segment: which area. Empty or unknown means the default area. */
  areaId: string;
  /** Everything after it, handed to the area's screen. */
  path: string;
}

/**
 * `#/devices/gate/streams` is the area `devices` and the path `gate/streams`. A query belongs to
 * the path: `#/devices?view=grid` is the area `devices` and the path `?view=grid`.
 */
export function parseRoute(hash: string): Route {
  const route = hash.replace(/^#\/?/, '');
  const queryAt = route.indexOf('?');
  const where = queryAt < 0 ? route : route.slice(0, queryAt);
  const query = queryAt < 0 ? '' : route.slice(queryAt);
  const [areaId = '', ...rest] = where.split('/');
  return { areaId, path: rest.join('/') + query };
}

export interface NavigationGuard {
  /** Returns true to let the address change to `to` (a hash such as `#/live`); false to stay (and ask). */
  allow: (to: string) => boolean;
  /** Whether leaving the app now would lose something (asked by the browser on unload). */
  dirty: () => boolean;
}

let guard: NavigationGuard | null = null;
let lastAllowed = typeof window === 'undefined' ? '' : window.location.hash;
let bypassTo: string | null = null;

/** Sets the guard (or removes it with null). The current address is the one it starts from. */
export function setNavigationGuard(next: NavigationGuard | null) {
  guard = next;
  lastAllowed = window.location.hash;
}

/** Goes to `hash`; with `force`, without asking the guard (after the person said yes). */
export function navigate(hash: string, { force = false }: { force?: boolean } = {}) {
  const target = hash.startsWith('#') ? hash : `#${hash}`;
  if (target === window.location.hash) return;
  if (force) bypassTo = target;
  window.location.hash = target;
}

/**
 * Puts `hash` in the address without a new history entry and without a `hashchange`: a filter or
 * a search typed into a page, which the page holds itself. The guard starts from it, so a refused
 * change later puts this address back, not the one before it.
 */
export function replaceAddress(hash: string) {
  const target = hash.startsWith('#') ? hash : `#${hash}`;
  if (target !== window.location.hash) {
    window.history.replaceState(
      window.history.state,
      '',
      `${window.location.pathname}${window.location.search}${target}`,
    );
  }
  lastAllowed = target;
}

function onHashChange(event: Event) {
  const to = window.location.hash;
  // The same address again: the address put back after a refusal, or a second event for one change.
  if (to === lastAllowed) return;
  if (bypassTo === to) {
    bypassTo = null;
    lastAllowed = to;
    return;
  }
  if (guard && !guard.allow(to)) {
    event.stopImmediatePropagation();
    window.history.replaceState(
      window.history.state,
      '',
      `${window.location.pathname}${window.location.search}${lastAllowed || '#'}`,
    );
    return;
  }
  lastAllowed = to;
}

function onBeforeUnload(event: BeforeUnloadEvent) {
  if (guard?.dirty()) {
    event.preventDefault();
  }
}

if (typeof window !== 'undefined') {
  window.addEventListener('hashchange', onHashChange);
  window.addEventListener('beforeunload', onBeforeUnload);
}
