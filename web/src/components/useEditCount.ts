import { useMemo, useRef } from 'react';

/** Counts what the person changes, so that a Save knows of a change made while it was on its way. */
export function useEditCount(): { add: () => void; now: () => number } {
  const count = useRef(0);
  return useMemo(
    () => ({
      add: () => {
        count.current += 1;
      },
      now: () => count.current,
    }),
    [],
  );
}
