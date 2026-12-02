import { useSyncExternalStore } from 'react';
import type { SaveFailure } from './components/saveFailure';

/**
 * What the person chose: follow the system, or one theme. It is kept with their account (Preferences ›
 * Account › Theme); this browser keeps a copy per person, so the first paint has it before the
 * account answers, and the next person on a shared browser never takes it.
 */
export type ThemeChoice = 'system' | 'light' | 'dark';
export type Theme = 'light' | 'dark';

/** The browser's own choice from before the theme followed the account: moved to one account, once. */
const BROWSER_KEY = 'bullseye.theme';
/** Who was signed in here last: the sign-in page and the first paint show their theme. */
const LAST_KEY = 'bullseye.theme.last';
/** One person's copy of their account's theme, in this browser. */
const userKey = (userId: string) => `bullseye.theme.user.${userId}`;
/** How long a refused save waits before each new try; after the last the control is marked. */
const RETRY_MS = [500, 1500];

const listeners = new Set<() => void>();
/** The signed-in person, once known: a choice made here is theirs. */
let user: string | null = null;

const isChoice = (value: unknown): value is ThemeChoice =>
  value === 'system' || value === 'light' || value === 'dark';

function readKey(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

function writeKey(key: string, value: string | null) {
  try {
    if (value === null) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, value);
  } catch {
    // Not remembered; it still applies to this page.
  }
}

/**
 * The choice to paint first: the copy of who was signed in here last, else the browser's own choice
 * from before. Storage can be missing or refuse (private windows): that is "system".
 */
export function readThemeChoice(): ThemeChoice {
  const last = readKey(LAST_KEY);
  const stored = last === null ? null : readKey(userKey(last));
  if (isChoice(stored)) return stored;
  const browser = readKey(BROWSER_KEY);
  return browser === 'light' || browser === 'dark' ? browser : 'system';
}

function systemTheme(): Theme {
  return typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-color-scheme: dark)').matches
    ? 'dark'
    : 'light';
}

/**
 * Sets `data-theme` on <html> (tokens.css reads it) and remembers the choice in this browser: as
 * the signed-in person's copy, or as the browser's own while no one is known.
 * "system" removes the attribute, so the `prefers-color-scheme` block of the tokens applies.
 */
export function applyThemeChoice(choice: ThemeChoice, remember = true) {
  const root = document.documentElement;
  if (choice === 'system') root.removeAttribute('data-theme');
  else root.setAttribute('data-theme', choice);
  if (remember) {
    if (user !== null) writeKey(userKey(user), choice);
    else writeKey(BROWSER_KEY, choice === 'system' ? null : choice);
  }
  for (const listener of listeners) listener();
}

/** Where a choice made here is saved besides this browser: the signed-in account, once known. */
let saveToAccount: ((choice: ThemeChoice) => void) | null = null;

/** Why the last choice could not be saved to the account, after its tries; null when it was. */
let failure: string | null = null;
const failureListeners = new Set<() => void>();

function setFailure(next: string | null) {
  if (failure === next) return;
  failure = next;
  for (const listener of failureListeners) listener();
}

/**
 * A choice the person made (Preferences, the top bar's theme button, More): applied, kept in this
 * browser and saved to their account. The one way every control changes the theme.
 */
export function chooseTheme(choice: ThemeChoice) {
  applyThemeChoice(choice);
  saveToAccount?.(choice);
}

/**
 * The account's refusal of the last choice, after it was tried again: for the Theme control's mark
 * (README rule 23). It goes once the mark has been shown, or a later save gets through.
 */
export function useThemeSaveFailure(): SaveFailure | null {
  const reason = useSyncExternalStore(
    (onChange) => {
      failureListeners.add(onChange);
      return () => {
        failureListeners.delete(onChange);
      };
    },
    () => failure,
  );
  return reason === null
    ? null
    : {
        reason,
        onEnd: () => {
          setFailure(null);
        },
      };
}

/** What the account part of the app needs: its saved preferences, and a way to save the theme. */
export interface ThemeAccount {
  read: () => Promise<{ theme: ThemeChoice | null }>;
  save: (choice: ThemeChoice) => Promise<unknown>;
}

/** Why a save failed, in a few words for the control's tooltip. */
const REFUSED = 'The theme could not be saved to your account.';

/**
 * Follows the signed-in account's theme. The session's copy (`theme`) applies at once, before the
 * first paint; else this person's copy in this browser. An account that never saved one takes the
 * browser's own choice from before, once, and only the first account does (it is moved, not
 * copied); after that the account's wins. A refused save is tried again, then marked on the Theme
 * control. Returns the way to stop, for when the person signs out.
 */
export function followAccountTheme(
  account: ThemeAccount,
  person: { id: string; theme?: ThemeChoice | null },
): () => void {
  let current = true;
  user = person.id;
  writeKey(LAST_KEY, person.id);
  const copy = readKey(userKey(person.id));
  const known = person.theme ?? (isChoice(copy) ? copy : null);
  if (known !== null) applyThemeChoice(known);
  else {
    // Nothing of this person's yet: the choice the account would take (the browser's own from
    // before, else System), at once, so the last person's theme never stays on screen while the
    // account is read or when it cannot be. Not remembered until the account says.
    const browser = readKey(BROWSER_KEY);
    applyThemeChoice(browser === 'light' || browser === 'dark' ? browser : 'system', false);
  }
  // A choice made before the account answers is the newest: the answer does not undo it.
  let chosen = false;
  let attempt = 0;
  const save = (choice: ThemeChoice, tries = 0) => {
    const mine = ++attempt;
    account.save(choice).then(
      () => {
        if (mine === attempt) setFailure(null);
      },
      () => {
        if (!current || mine !== attempt) return;
        const wait = RETRY_MS[tries];
        if (wait === undefined) {
          setFailure(REFUSED);
          return;
        }
        window.setTimeout(() => {
          if (current && mine === attempt) save(choice, tries + 1);
        }, wait);
      },
    );
  };
  saveToAccount = (choice) => {
    chosen = true;
    save(choice);
  };
  account.read().then(
    ({ theme }) => {
      if (!current || chosen) return;
      if (theme === null) {
        const browser = readKey(BROWSER_KEY);
        const moved = browser === 'light' || browser === 'dark' ? browser : 'system';
        writeKey(BROWSER_KEY, null);
        applyThemeChoice(moved);
        save(moved);
      } else applyThemeChoice(theme);
    },
    // Not read: what is shown stays, and nothing is moved.
    () => undefined,
  );
  return () => {
    current = false;
    saveToAccount = null;
    user = null;
    // A "not saved" mark is this person's: the next one's Theme control starts unmarked.
    setFailure(null);
  };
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
