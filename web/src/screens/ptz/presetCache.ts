import type { PtzPreset } from '../../api/types';

/**
 * Each camera's preset list, kept for this tab (sessionStorage) so that the menu and the panel show it at once and refresh it
 * in the background (stale while revalidate). The camera stays the truth: every open reads it again and replaces the cache.
 */
const key = (cameraId: string) => `bullseye.ptz.presets.${cameraId}`;

/** The cached list, or null when there is none (or storage is not there, or what it holds is not a list). */
export function readCachedPresets(cameraId: string): PtzPreset[] | null {
  try {
    const stored = window.sessionStorage.getItem(key(cameraId));
    if (stored === null) return null;
    const parsed: unknown = JSON.parse(stored);
    return Array.isArray(parsed) ? (parsed as PtzPreset[]) : null;
  } catch {
    return null;
  }
}

export function writeCachedPresets(cameraId: string, presets: readonly PtzPreset[]): void {
  try {
    window.sessionStorage.setItem(key(cameraId), JSON.stringify(presets));
  } catch {
    // Not kept; the next open reads the camera.
  }
}
