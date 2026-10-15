import { useSyncExternalStore } from 'react';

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

/** The phone layout's query: below the 768 px tablet width. */
export const PHONE_QUERY = '(max-width: 767px)';
