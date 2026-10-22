/*
 * The camera last watched in the one-camera view, kept for the browser so that the Recordings
 * item of the rail can open it again. Storage can be missing or refuse (a private window): then
 * nothing is remembered, and nothing else is affected.
 */
const KEY = 'bullseye.lastCamera';

export function rememberCamera(deviceId: string): void {
  try {
    window.localStorage.setItem(KEY, deviceId);
  } catch {
    // Not remembered.
  }
}

export function lastCamera(): string | null {
  try {
    return window.localStorage.getItem(KEY);
  } catch {
    return null;
  }
}
