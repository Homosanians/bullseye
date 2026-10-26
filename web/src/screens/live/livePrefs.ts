/*
 * The Live grid's choices of this browser (design 2.7, Task L7): how many columns All cameras and
 * automatic views show, and (for L8) whether the grid is a list. A phone wants 1 and a TV wants 5,
 * so they are kept per browser in `localStorage`, never on the box, and anyone may change them.
 * One in-memory store holds them, so that View options and the grid see a change at once.
 */
import { useSyncExternalStore } from 'react';
import { COLUMNS_CHOICES, type ColumnsChoice } from './layout';

const COLUMNS_KEY = 'bullseye.liveColumns';
const LIST_KEY = 'bullseye.liveListMode';

export interface LivePrefs {
  columns: ColumnsChoice;
  list: boolean;
}

/** Auto and Grid: a fresh browser, and one whose storage refuses. */
const DEFAULTS: LivePrefs = Object.freeze({ columns: 'auto', list: false });

const listeners = new Set<() => void>();
/**
 * The choices as this page knows them: read from the browser's storage once, then the source of
 * truth, so that a browser that will not keep them still has the page's own answer. One object,
 * replaced on a change only, as `useSyncExternalStore` needs. Null until read.
 */
let held: LivePrefs | null = null;

function parseColumns(raw: string | null): ColumnsChoice {
  return COLUMNS_CHOICES.find((choice) => String(choice) === raw) ?? 'auto';
}

function stored(): LivePrefs {
  try {
    const storage = window.localStorage;
    return {
      columns: parseColumns(storage.getItem(COLUMNS_KEY)),
      list: storage.getItem(LIST_KEY) === '1',
    };
  } catch {
    // Storage is blocked: the choices last as long as the page.
    return DEFAULTS;
  }
}

function read(): LivePrefs {
  held ??= stored();
  return held;
}

const tell = () => {
  listeners.forEach((listener) => {
    listener();
  });
};

/** The choices now. */
export function getLivePrefs(): LivePrefs {
  return read();
}

/** Changes some of the choices, for this browser. */
export function setLivePrefs(next: Partial<LivePrefs>): void {
  const was = read();
  const now: LivePrefs = { ...was, ...next };
  if (now.columns === was.columns && now.list === was.list) return;
  held = now;
  try {
    if (now.columns !== was.columns) window.localStorage.setItem(COLUMNS_KEY, String(now.columns));
    if (now.list !== was.list) window.localStorage.setItem(LIST_KEY, now.list ? '1' : '0');
  } catch {
    // Not kept past this page.
  }
  tell();
}

/** Another tab of this browser changed them. */
function onStorage(event: StorageEvent) {
  if (event.key !== null && event.key !== COLUMNS_KEY && event.key !== LIST_KEY) return;
  const was = read();
  const now = stored();
  if (now.columns === was.columns && now.list === was.list) return;
  held = now;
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

const serverSnapshot = () => DEFAULTS;

/** The choices and their setter, shared by View options and the grid. */
export function useLivePrefs(): [LivePrefs, (next: Partial<LivePrefs>) => void] {
  const prefs = useSyncExternalStore(subscribe, read, serverSnapshot);
  return [prefs, setLivePrefs];
}
