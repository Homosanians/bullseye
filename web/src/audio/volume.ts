/*
 * The sound's volume: one level for every tile, since only one plays at a
 * time, set by the speaker's slider on a desktop and remembered by this browser. Whether a tile is
 * unmuted is never remembered (D13); only the level is. A phone has no slider: its own buttons set
 * the level (an iPhone ignores a page's volume anyway).
 */
import { useSyncExternalStore } from 'react';

const VOLUME_KEY = 'bullseye.audio.volume';
const DEFAULT_VOLUME = 1;

/** The level this browser remembers, 0 to 1, or full. Storage may be missing, blocked or full. */
function readVolume(): number {
  try {
    const stored = window.localStorage.getItem(VOLUME_KEY);
    if (stored === null) return DEFAULT_VOLUME;
    const value = Number(stored);
    return Number.isFinite(value) && value >= 0 && value <= 1 ? value : DEFAULT_VOLUME;
  } catch {
    return DEFAULT_VOLUME;
  }
}

function writeVolume(value: number): void {
  try {
    window.localStorage.setItem(VOLUME_KEY, String(value));
  } catch {
    // Not remembered; it still holds for this visit.
  }
}

let volume: number | null = null;
const listeners = new Set<() => void>();

/** The level now, read from storage the first time. */
export function currentVolume(): number {
  volume ??= readVolume();
  return volume;
}

/** Sets the level for every tile (clamped to 0 to 1) and remembers it. */
export function setVolume(next: number): void {
  const value = Math.min(1, Math.max(0, next));
  if (value === currentVolume()) return;
  volume = value;
  writeVolume(value);
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** The level, rendering again when it changes. */
export function useVolume(): number {
  return useSyncExternalStore(subscribe, currentVolume, currentVolume);
}

/** Forgets the level read, so that a test starts from storage again. For tests. */
export function resetVolumeForTests(): void {
  volume = null;
}
