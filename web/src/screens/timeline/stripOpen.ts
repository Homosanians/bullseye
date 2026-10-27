/** Whether the timeline's strip of event pictures is open: remembered per browser. */
const KEY = 'bullseye.timeline.eventPictures';

export function readStripOpen(): boolean {
  try {
    return window.localStorage.getItem(KEY) === '1';
  } catch {
    // Storage blocked: the strip starts closed.
    return false;
  }
}

export function writeStripOpen(open: boolean): void {
  try {
    window.localStorage.setItem(KEY, open ? '1' : '0');
  } catch {
    // Storage blocked: the choice lasts as long as the page.
  }
}
