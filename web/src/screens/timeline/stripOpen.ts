/** Whether the timeline's strip of event pictures is open: remembered per browser. */
const KEY = 'bullseye.timeline.eventPictures';

/** What this browser chose, or `fallback` while it has chosen nothing (or storage is blocked). */
export function readStripOpen(fallback = false): boolean {
  try {
    const stored = window.localStorage.getItem(KEY);
    return stored === null ? fallback : stored === '1';
  } catch {
    // Storage blocked: the strip starts as the layout wants it.
    return fallback;
  }
}

export function writeStripOpen(open: boolean): void {
  try {
    window.localStorage.setItem(KEY, open ? '1' : '0');
  } catch {
    // Storage blocked: the choice lasts as long as the page.
  }
}
