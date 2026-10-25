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
/**
 * The choice as this page knows it: read from the browser's storage once, then the source of
 * truth, so that a browser that will not keep it still has the page's own answer. Null until read.
 */
let held: boolean | null = null;

function stored(): boolean {
  try {
    return window.localStorage.getItem(KEY) === '1';
  } catch {
    // Storage is blocked: the choice lasts as long as the page.
    return false;
  }
}

function read(): boolean {
  held ??= stored();
  return held;
}

const tell = () => {
  listeners.forEach((listener) => {
    listener();
  });
};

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
  tell();
}

/** Another tab of this browser changed it. */
function onStorage(event: StorageEvent) {
  if (event.key !== null && event.key !== KEY) return;
  held = stored();
  tell();
}

const subscribe = (listener: () => void) => {
  if (listeners.size === 0) window.addEventListener('storage', onStorage);
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
    if (listeners.size === 0) window.removeEventListener('storage', onStorage);
  };
};

/** The option's switch, shared by the View options and the tiles. */
export function useKeepSubOpen(): [boolean, (on: boolean) => void] {
  const on = useSyncExternalStore(subscribe, read, () => false);
  return [on, setKeepSubOpen];
}
