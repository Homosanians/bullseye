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

/**
 * The address of a camera's one-camera view, live, with its click-to-move calibration started (`?calibrate=ptz`): the camera's
 * PTZ settings open it. The view drops the query once it has started, so a reload does not start it again.
 */
export function calibrateHref(deviceId: string): string {
  return `${liveHref(deviceId)}?calibrate=ptz`;
}

/** Whether a path asks for the PTZ calibration (`?calibrate=ptz`). */
export function calibrateIn(path: string): boolean {
  const at = path.indexOf('?');
  return at >= 0 && new URLSearchParams(path.slice(at + 1)).get('calibrate') === 'ptz';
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

/** The tabs of a camera's panel that an address can open (`CameraPanelTab`). */
const PANEL_TABS = ['overview', 'settings', 'streams', 'zones', 'notifications'] as const;
export type LivePanelTab = (typeof PANEL_TABS)[number];

/**
 * The camera's settings over its one-camera view, on `tab` (`?settings=zones`): deep-linkable, and
 * opened as a step of the history, so that Back closes it. Devices' "Edit on the full picture"
 * opens the Zones tab.
 */
export function cameraSettingsHref(deviceId: string, tab: LivePanelTab, atMs?: number): string {
  return withSettings(liveHref(deviceId, atMs), tab);
}

/** An address of the live area with the camera's settings open on `tab`, or without them for null. */
export function withSettings(href: string, tab: LivePanelTab | null): string {
  const at = href.indexOf('?');
  const base = at < 0 ? href : href.slice(0, at);
  const query = new URLSearchParams(at < 0 ? '' : href.slice(at + 1));
  query.delete('settings');
  if (tab !== null) query.set('settings', tab);
  const text = query.toString();
  return text === '' ? base : `${base}?${text}`;
}

/** The tab of the camera's settings a path opens (`?settings=<tab>`), or null when they are shut. */
export function settingsIn(path: string): LivePanelTab | null {
  const at = path.indexOf('?');
  if (at < 0) return null;
  const value = new URLSearchParams(path.slice(at + 1)).get('settings');
  return PANEL_TABS.find((tab) => tab === value) ?? null;
}
