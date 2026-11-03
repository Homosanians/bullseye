/*
 * Whether the "Storage per camera" section is open: closed by default, the choice remembered in
 * this browser (as the storage bar's By quality | By camera is), and shared by every place that
 * opens it, such as the bar's "and 94 more" line.
 */
import { useSyncExternalStore } from 'react';

const KEY = 'bullseye.storage-per-camera';
const listeners = new Set<() => void>();
/** The choice where the browser keeps nothing: it lasts as long as the page. */
let unkept = false;
/** Set by a line that opened the section from another page: the section goes to itself once there. */
let goTo = false;

function read(): boolean {
  try {
    return window.localStorage.getItem(KEY) === 'open';
  } catch {
    return unkept;
  }
}

function tell() {
  listeners.forEach((listener) => {
    listener();
  });
}

/** Opens or closes the section, and remembers it. */
export function setPerCameraOpen(open: boolean): void {
  unkept = open;
  try {
    window.localStorage.setItem(KEY, open ? 'open' : 'closed');
  } catch {
    // Not kept past this page.
  }
  tell();
}

/** Opens the section and asks it to scroll itself into view when it is next drawn. */
export function openPerCameraAndGo(): void {
  goTo = true;
  setPerCameraOpen(true);
}

/** True once after `openPerCameraAndGo`: the section then scrolls itself into view. */
export function takeGoTo(): boolean {
  const asked = goTo;
  goTo = false;
  return asked;
}

function onStorage(event: StorageEvent) {
  if (event.key !== null && event.key !== KEY) return;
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

/** The section's open state, and how to change it. */
export function usePerCameraOpen(): [boolean, (open: boolean) => void] {
  const open = useSyncExternalStore(subscribe, read, () => false);
  return [open, setPerCameraOpen];
}
