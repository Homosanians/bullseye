/*
 * "Keep sub streams of all cameras open" (Phase 1b): a View option, remembered per browser. When
 * it is on, a grid tile that scrolls out of view keeps its low quality stream connected, so that
 * it shows a picture at once when it comes back. This file holds the choice; what a tile does
 * with it is in LiveTile.tsx, and the order in which tiles keep their places in
 * video/keepRanking.ts.
 */
import { useSyncExternalStore } from 'react';

const KEY = 'bullseye.keepSubOpen';
const listeners = new Set<() => void>();
/** What this tab holds when the browser would not let it keep the choice. */
let held = false;

function read(): boolean {
  try {
    const stored = window.localStorage.getItem(KEY);
    if (stored !== null) return stored === '1';
  } catch {
    // Storage is blocked: the choice lasts as long as the page.
  }
  return held;
}

/** Whether the grid keeps the sub streams of tiles out of view open. */
export function getKeepSubOpen(): boolean {
  return read();
}

/** Turns it on or off, for this browser. */
export function setKeepSubOpen(on: boolean): void {
  held = on;
  try {
    window.localStorage.setItem(KEY, on ? '1' : '0');
  } catch {
    // Not kept past this page.
  }
  listeners.forEach((listener) => {
    listener();
  });
}

const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
};

/** The option's switch, shared by the View options and the tiles. */
export function useKeepSubOpen(): [boolean, (on: boolean) => void] {
  const on = useSyncExternalStore(subscribe, read, () => false);
  return [on, setKeepSubOpen];
}
