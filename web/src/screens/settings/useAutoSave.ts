import { useCallback, useRef, useState } from 'react';

export interface AutoSave<T> {
  /** What the controls show: the change at once, then what the server kept; null until loaded. */
  value: T | null;
  /** The server's value as read: what the controls show, and what a failed save goes back to. */
  load: (saved: T) => void;
  /** Shows `next` at once and saves it; `control` names the control that changed. */
  change: (next: T, control: string) => void;
  /** The control whose last save failed (it shows the value before it, marked); null when none. */
  failed: string | null;
}

/**
 * The owner's rule for a control that saves itself: it shows the change at once and saves it, one
 * save after another in the order made. A failed save puts back what the server last kept and
 * marks the control that changed, with no error line and no "Saved" text.
 */
export function useAutoSave<T>(save: (next: T) => Promise<T>): AutoSave<T> {
  const [value, setValue] = useState<T | null>(null);
  const [failed, setFailed] = useState<string | null>(null);
  const kept = useRef<T | null>(null);
  const queue = useRef<Promise<void>>(Promise.resolve());
  const latest = useRef(0);

  const load = useCallback((saved: T) => {
    kept.current = saved;
    setValue(saved);
  }, []);

  const change = useCallback(
    (next: T, control: string) => {
      const turn = ++latest.current;
      setValue(next);
      setFailed(null);
      queue.current = queue.current.then(async () => {
        try {
          const stored = await save(next);
          kept.current = stored;
          if (turn === latest.current) setValue(stored);
        } catch {
          if (turn === latest.current) {
            setValue(kept.current);
            setFailed(control);
          }
        }
      });
    },
    [save],
  );

  return { value, load, change, failed };
}
