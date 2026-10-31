import { useSyncExternalStore } from 'react';

/** What the person chose: follow the system, or one theme for this browser. */
export type ThemeChoice = 'system' | 'light' | 'dark';
export type Theme = 'light' | 'dark';

const KEY = 'bullseye.theme';
const listeners = new Set<() => void>();

/** The stored choice. Storage can be missing or refuse (private windows): that is "system". */
export function readThemeChoice(): ThemeChoice {
  try {
    const stored = window.localStorage.getItem(KEY);
    return stored === 'light' || stored === 'dark' ? stored : 'system';
  } catch {
    return 'system';
  }
}

function systemTheme(): Theme {
  return typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-color-scheme: dark)').matches
    ? 'dark'
    : 'light';
}

/**
 * Sets `data-theme` on <html> (tokens.css reads it) and remembers the choice in this browser.
 * "system" removes the attribute, so the `prefers-color-scheme` block of the tokens applies.
 */
export function applyThemeChoice(choice: ThemeChoice, remember = true) {
  const root = document.documentElement;
  if (choice === 'system') root.removeAttribute('data-theme');
  else root.setAttribute('data-theme', choice);
  if (remember) {
    try {
      if (choice === 'system') window.localStorage.removeItem(KEY);
      else window.localStorage.setItem(KEY, choice);
    } catch {
      // Not remembered; it still applies to this page.
    }
  }
  for (const listener of listeners) listener();
}

/**
 * The phone's status bar (and the strip around the camera notch) takes the top bar's colour,
 * `--color-surface-bar`, in the theme shown now: index.html says it per system theme, and this
 * follows a chosen theme too. Both metas get it, so whichever the browser reads is right.
 */
export function syncThemeColor() {
  const colour = getComputedStyle(document.documentElement)
    .getPropertyValue('--color-surface-bar')
    .trim();
  if (colour === '') return;
  for (const meta of document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]')) {
    meta.content = colour;
  }
}

/** Keeps the status bar in step with the theme: a choice made here, or the system's changing. */
export function watchThemeColor() {
  syncThemeColor();
  listeners.add(syncThemeColor);
  if (typeof window.matchMedia === 'function') {
    window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', syncThemeColor);
  }
}

function subscribe(onChange: () => void) {
  listeners.add(onChange);
  const query =
    typeof window.matchMedia === 'function'
      ? window.matchMedia('(prefers-color-scheme: dark)')
      : null;
  query?.addEventListener('change', onChange);
  return () => {
    listeners.delete(onChange);
    query?.removeEventListener('change', onChange);
  };
}

function currentChoice(): ThemeChoice {
  const attribute = document.documentElement.getAttribute('data-theme');
  return attribute === 'light' || attribute === 'dark' ? attribute : 'system';
}

/** The choice and the theme it resolves to now, kept up to date. */
export function useTheme(): { choice: ThemeChoice; theme: Theme } {
  const choice = useSyncExternalStore(subscribe, currentChoice);
  const system = useSyncExternalStore(subscribe, systemTheme);
  return { choice, theme: choice === 'system' ? system : choice };
}
