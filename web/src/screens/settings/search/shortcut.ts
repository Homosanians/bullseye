/*
 * Ctrl+K (Cmd+K on a Mac) opens the settings search from anywhere in the app. The shell listens
 * for the keys and asks for the search; the settings screen, once it is in the page, takes the
 * request and puts the focus in its search field.
 */
import { shortcutKey } from '../../shortcutKey';

/** The event the settings screen listens for while it is in the page. */
export const SEARCH_REQUEST = 'bullseye:settings-search';

/** A request older than this was for a page that never came (a refused change of address). */
const REQUEST_LIFETIME_MS = 5000;

let requestedAt: number | null = null;

/**
 * Ctrl+K or Cmd+K, without other modifiers. The K of the keycap, or its place on a layout that
 * types no Latin there (Russian: the key gives "л"), by `shortcutKey`.
 */
export function isSearchShortcut(event: KeyboardEvent): boolean {
  return (
    shortcutKey(event) === 'k' &&
    (event.ctrlKey || event.metaKey) &&
    !event.altKey &&
    !event.shiftKey
  );
}

/** Asks for the settings search: now, if the settings are in the page, else when they come. */
export function requestSearch() {
  requestedAt = performance.now();
  window.dispatchEvent(new Event(SEARCH_REQUEST));
}

/** Whether the search was asked for (and not yet answered); answering it clears it. */
export function takeSearchRequest(): boolean {
  const asked = requestedAt !== null && performance.now() - requestedAt < REQUEST_LIFETIME_MS;
  requestedAt = null;
  return asked;
}
