import type { PtzCapabilities } from '../../api/types';

/**
 * Each camera's PTZ capabilities, kept for this tab (sessionStorage) so that the PTZ controls show the moment the view opens, also after a
 * reload, and the box is asked again in the background (stale while revalidate, as the presets are: `presetCache`). A camera's PTZ rarely
 * changes; the box stays the truth, and a refusal (403, 404) drops what is kept.
 */
const key = (cameraId: string) => `bullseye.ptz.caps.${cameraId}`;

function looksLikeCaps(value: unknown): value is PtzCapabilities {
  if (typeof value !== 'object' || value === null) return false;
  const caps = value as { hasPtz?: unknown; offer?: unknown };
  if (typeof caps.hasPtz !== 'boolean' || typeof caps.offer !== 'object' || caps.offer === null)
    return false;
  const offer = caps.offer as { move?: unknown; nudge?: unknown };
  return typeof offer.move === 'boolean' && typeof offer.nudge === 'boolean';
}

/** The kept capabilities, or null when there are none (or storage is not there, or what it holds is not capabilities). */
export function readCachedCaps(cameraId: string): PtzCapabilities | null {
  try {
    const stored = window.sessionStorage.getItem(key(cameraId));
    if (stored === null) return null;
    const parsed: unknown = JSON.parse(stored);
    return looksLikeCaps(parsed) ? parsed : null;
  } catch {
    return null;
  }
}

export function writeCachedCaps(cameraId: string, caps: PtzCapabilities): void {
  try {
    window.sessionStorage.setItem(key(cameraId), JSON.stringify(caps));
  } catch {
    // Not kept; the next opening waits for the box.
  }
}

export function forgetCachedCaps(cameraId: string): void {
  try {
    window.sessionStorage.removeItem(key(cameraId));
  } catch {
    // Nothing kept to forget.
  }
}
