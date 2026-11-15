import { useSyncExternalStore } from 'react';
import { PANEL_UNDOCKED_QUERY } from '../breakpoints';

/** Whether a media query matches now, kept up to date; false where there is no `matchMedia`. */
export function useMediaQuery(query: string): boolean {
  return useSyncExternalStore(
    (onChange) => {
      if (typeof window.matchMedia !== 'function') return () => undefined;
      const list = window.matchMedia(query);
      list.addEventListener('change', onChange);
      return () => {
        list.removeEventListener('change', onChange);
      };
    },
    () => typeof window.matchMedia === 'function' && window.matchMedia(query).matches,
  );
}

/**
 * Whether a side panel docks beside its page here (from `PANEL_DOCK_MIN_PX`); below that it is
 * `modal`, over the page. Every page that docks a panel asks this one rule, for the panel's mode
 * and for the room it leaves beside it, so the two never disagree.
 */
export function usePanelDocks(): boolean {
  return !useMediaQuery(PANEL_UNDOCKED_QUERY);
}

export { PHONE_QUERY } from '../breakpoints';
