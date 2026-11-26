import type { Updates } from './types';

/**
 * The newest `GET updates` answer any screen got (Settings, System, Updates after Check now or
 * Update now), passed to the shell's `UpdateNotice`, so the strip and the page never disagree
 * until the next hourly read.
 */
const listeners = new Set<(updates: Updates) => void>();

export function publishUpdates(updates: Updates): void {
  for (const listener of listeners) listener(updates);
}

export function onUpdates(listener: (updates: Updates) => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}
