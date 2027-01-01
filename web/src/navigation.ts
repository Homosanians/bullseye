/**
 * The app's addresses, and the one guard on leaving a page: a screen with unsaved changes registers a
 * function that is asked before each change of the address and may refuse it (and ask the person first).
 *
 * The routes are the hash, and the shell renders the new route as soon as the hash changes. A link and
 * `navigate` ask the guard first, so a refusal changes nothing. The browser's Back and Forward change
 * the address before anyone can be asked: the `hashchange` listener is registered when this module
 * loads, before the shell subscribes (App imports it), stops the event and goes back the same number
 * of steps. It knows how many from the place each entry of the history carries in its state. Leaving
 * the app (closing the tab, reloading) is asked by the browser through `beforeunload` while a guard is
 * set.
 *
 * So every step is made here (`navigate`, `replaceAddress`), never with `location.hash =` or
 * `location.replace`: an entry made past this module has no place.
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

/**
 * Where an entry of the history stands: entries of one run are counted one by one, and nothing is
 * known of how far apart two runs are. An entry without a place (an address typed by hand, one left by
 * a version that counted none) starts a run.
 */
interface Place {
  run: string;
  at: number;
}

const PLACE = 'bullseyePlace';

function placeIn(state: unknown): Place | null {
  return ((state as Record<string, unknown> | null)?.[PLACE] as Place | undefined) ?? null;
}

const addressOf = (hash: string) =>
  `${window.location.pathname}${window.location.search}${hash || '#'}`;

const newRun = (): Place => ({ run: `${String(Date.now())}-${String(Math.random())}`, at: 0 });

let guard: NavigationGuard | null = null;
/** The address the shell shows: the last one let through. */
let lastAllowed = typeof window === 'undefined' ? '' : window.location.hash;
/** Where the entry of that address stands. */
let place: Place = newRun();
/** The way Back or Forward was going when it was refused, for whoever says to go on after all. */
let refused: { to: string; steps: number } | null = null;
/** A refused step is being taken back: the browser still stands on the refused address for a moment. */
let returning = false;
/** What was asked for in that moment. */
let waiting: (() => void) | null = null;
/** A step of the history the person agreed to already. */
let agreed: string | null = null;

/** Writes the place into the entry the browser stands on. */
function mark() {
  const state = window.history.state as Record<string, unknown> | null;
  window.history.replaceState({ ...state, [PLACE]: place }, '');
}

/** The address let through last, while a refused one is being taken back; else the browser's own. */
export function currentHash(): string {
  return returning ? lastAllowed : window.location.hash;
}

/** Sets the guard (or removes it with null). The current address is the one it starts from. */
export function setNavigationGuard(next: NavigationGuard | null) {
  guard = next;
  lastAllowed = currentHash();
}

/**
 * Goes to `hash`, as a step of the history or, with `replace`, in place of the one shown. With
 * `force`, without asking the guard (after the person said yes): where Back or Forward was refused on
 * its way there, it takes that way.
 */
export function navigate(
  hash: string,
  { force = false, replace = false }: { force?: boolean; replace?: boolean } = {},
) {
  if (returning) {
    waiting = () => {
      navigate(hash, { force, replace });
    };
    return;
  }
  // As the browser writes it: the guard and the address compare it.
  const target = new URL(hash.startsWith('#') ? hash : `#${hash}`, window.location.href).hash;
  if (target === window.location.hash) return;
  if (refused?.to !== target) refused = null;
  if (!force && guard !== null && !guard.allow(target)) return;
  if (refused !== null) {
    const { steps } = refused;
    refused = null;
    agreed = target;
    window.history.go(steps);
    return;
  }
  lastAllowed = target;
  if (replace) window.location.replace(target || '#');
  else {
    place = { ...place, at: place.at + 1 };
    window.location.hash = target;
  }
  mark();
}

/**
 * Puts `hash` in the address without a new history entry and without a `hashchange`: a filter or
 * a search typed into a page, which the page holds itself. The guard starts from it, so a refused
 * change later puts this address back, not the one before it.
 */
export function replaceAddress(hash: string) {
  const target = hash.startsWith('#') ? hash : `#${hash}`;
  if (!returning && target !== window.location.hash) {
    window.history.replaceState(window.history.state, '', addressOf(target));
  }
  lastAllowed = target;
}

/** The refused step is taken back: the browser stands on the entry of the address shown again. */
function returned() {
  returning = false;
  if (window.location.hash !== lastAllowed) {
    window.history.replaceState(window.history.state, '', addressOf(lastAllowed));
  }
  const next = waiting;
  waiting = null;
  next?.();
}

/** Puts the address shown onto the entry the browser stands on: how far that one is, nobody knows. */
function putBackHere() {
  window.history.replaceState(window.history.state, '', addressOf(lastAllowed));
  mark();
}

function onHashChange(event: Event) {
  const to = window.location.hash;
  const there = placeIn(window.history.state);
  const steps = there?.run === place.run ? there.at - place.at : null;
  if (returning) {
    event.stopImmediatePropagation();
    if (steps === null) putBackHere();
    // Another Back was pressed meanwhile: from there it is another number of steps.
    else if (steps !== 0) {
      window.history.go(-steps);
      return;
    }
    returned();
    return;
  }
  const agreedTo = agreed === to;
  agreed = null;
  // The same address again: a step made here, which asked already, or a second event for one change.
  if (to === lastAllowed) {
    standHere();
    return;
  }
  if (!agreedTo && guard !== null && !guard.allow(to)) {
    event.stopImmediatePropagation();
    if (steps === null || steps === 0) {
      refused = null;
      putBackHere();
      return;
    }
    refused = { to, steps };
    returning = true;
    window.history.go(-steps);
    return;
  }
  refused = null;
  lastAllowed = to;
  place = there ?? newRun();
  if (there === null) mark();
}

/** Two entries beside each other with one address: no `hashchange` tells them apart. */
function onPopState() {
  if (!returning && window.location.hash === lastAllowed) standHere();
}

/** The address shown is the one the browser stands on: its entry is the place from now on. */
function standHere() {
  const there = placeIn(window.history.state);
  if (there === null) mark();
  else if (there.run !== place.run || there.at !== place.at) {
    place = there;
    refused = null;
  }
}

/** A plain press on a link to a place of the app is a step like any other: the guard is asked first. */
function onClick(event: MouseEvent) {
  if (event.defaultPrevented || event.button !== 0) return;
  if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
  const link = event.target instanceof Element ? event.target.closest('a[href^="#/"]') : null;
  if (link === null || link.hasAttribute('download')) return;
  if ((link.getAttribute('target') ?? '_self') !== '_self') return;
  event.preventDefault();
  // A link is a step of its own, also to where a refused Back was going.
  refused = null;
  navigate(link.getAttribute('href') ?? '');
}

function onBeforeUnload(event: BeforeUnloadEvent) {
  if (guard?.dirty()) {
    event.preventDefault();
  }
}

if (typeof window !== 'undefined') {
  place = placeIn(window.history.state) ?? place;
  mark();
  window.addEventListener('hashchange', onHashChange);
  window.addEventListener('popstate', onPopState);
  window.addEventListener('click', onClick);
  window.addEventListener('beforeunload', onBeforeUnload);
}
