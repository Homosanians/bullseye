/*
 * The addresses of the live area. `#/live` is the grid, `#/live?at=<UTC ms>` the grid in
 * Playback, `#/live/<camera>` the one-camera view live, and `#/live/<camera>?at=<UTC ms>` the
 * same view in Playback at that moment.
 */

/**
 * The address of a camera's one-camera view, in Playback at `atMs` when given. Without a camera,
 * `#/live` is the grid live and `#/live?at=<UTC ms>` the grid in Playback at that moment.
 */
export function liveHref(deviceId?: string, atMs?: number): string {
  if (deviceId === undefined)
    return atMs === undefined ? '#/live' : `#/live?at=${Math.round(atMs)}`;
  const base = `#/live/${encodeURIComponent(deviceId)}`;
  return atMs === undefined ? base : `${base}?at=${Math.round(atMs)}`;
}

/** The path of a route without its query. */
function withoutQuery(path: string): string {
  const at = path.indexOf('?');
  return at < 0 ? path : path.slice(0, at);
}

/** The camera a path of the live area opens large, or null for the grid. */
export function openedIn(path: string): string | null {
  const [first = ''] = withoutQuery(path).split('/');
  if (first === '') return null;
  try {
    return decodeURIComponent(first);
  } catch {
    return first;
  }
}

/** The moment a path asks to play (`?at=<UTC ms>`), or null for live. */
export function atIn(path: string): number | null {
  const at = path.indexOf('?');
  if (at < 0) return null;
  const value = new URLSearchParams(path.slice(at + 1)).get('at');
  if (value === null || !/^\d{1,15}$/.test(value)) return null;
  const ms = Number(value);
  return Number.isSafeInteger(ms) ? ms : null;
}
