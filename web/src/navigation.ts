/**
 * The app's addresses, and the one guard on leaving a page: a screen with unsaved changes registers a
 * function that is asked before each change of the address and may refuse it (and ask the person first).
 *
 * The routes are the hash, and the shell renders the new route as soon as the hash changes. A link and
 * `navigate` ask the guard first, so a refusal changes nothing. The browser's Back and Forward change
 * the address before anyone can be asked: they are heard by `popstate`, which tells of every arrival,
 * and a refused one goes back the same number of steps. How many is known from the place each entry of
 * the history carries in its state. The `hashchange` the shell renders by comes after it, and is kept
 * from the shell while a refused step is taken back: this module's listener is registered first (App
 * imports it). Leaving the app (closing the tab, reloading) is asked by the browser through
 * `beforeunload` while a guard is set.
 *
 * So every step is made here (`navigate`, `replaceAddress`), never with `location.hash =` or
 * `location.replace`: only the browsers that number their entries themselves know the place of an entry
 * made past this module.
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
 * a version that counted none) starts a run where the browser does not say how far it is.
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
/** The browser's own number of that entry, where it has one. */
let entry: number | null = null;
/** The way Back or Forward was going when it was refused, for whoever says to go on after all. */
let refused: { to: string; steps: number } | null = null;
/**
 * A refused step is being taken back: the browser still stands on the refused address for a moment. It
 * ends by the place reached, whatever events came on the way, and never lasts: see `settle`.
 */
interface Return {
  timer: ReturnType<typeof setTimeout>;
  /** More steps are on their way than the one taken back (Back pressed twice): wait until they rest. */
  strayed: boolean;
  tries: number;
}
let returning: Return | null = null;
/** How long after the last arrival the steps count as rested, once there were more than one. */
const REST_MS = 100;
/** How long a step back may take; a browser may also drop it. */
const ARRIVE_MS = 500;
const TRIES = 3;
/** What was asked for in that moment. */
let waiting: (() => void) | null = null;
/** A step of the history the person agreed to already. */
let agreed: string | null = null;

/** The browser's number of the entry it stands on: older browsers give none. */
function entryNow(): number | null {
  const own = (window as { navigation?: Navigation }).navigation;
  return own?.currentEntry?.index ?? null;
}

/** The address shown is the entry the browser stands on, and that one's place is `next`. */
function stand(next: Place) {
  place = next;
  entry = entryNow();
  mark();
}

/** How many steps the browser stands from the entry of the address shown; null where nobody knows. */
function stepsAway(): number | null {
  const there = placeIn(window.history.state);
  if (there?.run === place.run) return there.at - place.at;
  const now = entryNow();
  return now === null || entry === null ? null : now - entry;
}

/** Writes the place into the entry the browser stands on. */
function mark() {
  const state = window.history.state as Record<string, unknown> | null;
  window.history.replaceState({ ...state, [PLACE]: place }, '');
}

/** The address let through last, while a refused one is being taken back; else the browser's own. */
export function currentHash(): string {
  return returning !== null ? lastAllowed : window.location.hash;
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
  if (returning !== null) {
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
  agreed = null;
  lastAllowed = target;
  const next = replace ? place : { ...place, at: place.at + 1 };
  if (replace) window.location.replace(target || '#');
  else window.location.hash = target;
  stand(next);
}

/**
 * Puts `hash` in the address without a new history entry and without a `hashchange`: a filter or
 * a search typed into a page, which the page holds itself. The guard starts from it, so a refused
 * change later puts this address back, not the one before it.
 */
export function replaceAddress(hash: string) {
  const target = hash.startsWith('#') ? hash : `#${hash}`;
  if (returning === null && target !== window.location.hash) {
    window.history.replaceState(window.history.state, '', addressOf(target));
  }
  lastAllowed = target;
}

/** Takes a refused step back: `steps` from the address shown to where the browser stands. */
function takeBack(steps: number, tries: number, strayed: boolean) {
  returning = { timer: setTimeout(settle, ARRIVE_MS), strayed, tries };
  window.history.go(-steps);
}

/**
 * The steps rest, or one that was waited for did not come. At the entry of the address shown all is as it
 * was; elsewhere it is gone back to again, and in the end the address shown is put where the browser
 * stands: the history may lose an entry by that, but nothing waits for good.
 */
function settle() {
  const steps = stepsAway();
  const tries = returning?.tries ?? TRIES;
  if (steps !== null && steps !== 0 && tries < TRIES) {
    takeBack(steps, tries + 1, true);
    return;
  }
  if (steps !== 0) putBackHere();
  returning = null;
  if (window.location.hash !== lastAllowed) {
    window.history.replaceState(window.history.state, '', addressOf(lastAllowed));
  }
  const next = waiting;
  waiting = null;
  next?.();
}

/** Puts the address shown onto the entry the browser stands on. */
function putBackHere() {
  window.history.replaceState(window.history.state, '', addressOf(lastAllowed));
  stand(place);
}

/** The browser arrived at another address. Whether the shell may show it. */
function arrive(): boolean {
  const to = window.location.hash;
  const steps = stepsAway();
  const agreedTo = agreed === to;
  agreed = null;
  if (!agreedTo && guard !== null && !guard.allow(to)) {
    if (steps === null || steps === 0) {
      refused = null;
      putBackHere();
    } else {
      refused = { to, steps };
      takeBack(steps, 1, false);
    }
    return false;
  }
  refused = null;
  lastAllowed = to;
  const there = placeIn(window.history.state);
  stand(there ?? (steps === null ? newRun() : { ...place, at: place.at + steps }));
  return true;
}

function onPopState() {
  if (returning !== null) {
    clearTimeout(returning.timer);
    // At once where nothing else is on its way, but after the `hashchange` of this arrival.
    if (stepsAway() !== 0) returning.strayed = true;
    returning.timer = setTimeout(settle, returning.strayed ? REST_MS : 0);
    return;
  }
  if (window.location.hash !== lastAllowed) arrive();
  // The same address: a step made here, or two entries of one address, which no `hashchange` tells apart.
  else standHere();
}

/** Comes after `popstate`, which has settled the matter already in every browser. */
function onHashChange(event: Event) {
  if (returning !== null || (window.location.hash !== lastAllowed && !arrive()))
    event.stopImmediatePropagation();
}

/** The address shown is the one the browser stands on: its entry is the place from now on. */
function standHere() {
  const steps = stepsAway();
  if (steps !== 0) refused = null;
  stand(placeIn(window.history.state) ?? { ...place, at: place.at + (steps ?? 0) });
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
  stand(placeIn(window.history.state) ?? place);
  window.addEventListener('hashchange', onHashChange);
  window.addEventListener('popstate', onPopState);
  window.addEventListener('click', onClick);
  window.addEventListener('beforeunload', onBeforeUnload);
}
