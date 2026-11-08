import { useCallback, useRef, useState } from 'react';

export interface AutoSave<T> {
  /** What the controls show: the change at once, then what the server kept; null until loaded. */
  value: T | null;
  /** The server's value as read: what the controls show, and what a failed save goes back to. */
  load: (saved: T) => void;
  /** Shows `next` at once and saves it; `control` names the control that changed. */
  change: (next: T, control: string) => void;
}

export interface AutoSaveEvents {
  /** A control's save took: its failure mark goes (`useSaveFailures().succeed`). */
  onSaved: (control: string) => void;
  /** A control's save failed and its value went back: mark it (`useSaveFailures().fail`). */
  onFailed: (control: string, error: unknown) => void;
}

/**
 * The owner's rule for a control that saves itself (README rule 23): it shows the change at once
 * and saves it, one save after another in the order made. A failed save puts back what the server
 * last kept and tells `onFailed`, which marks the control (`useSaveFailures`), with no error line
 * and no "Saved" text.
 */
export function useAutoSave<T>(
  save: (next: T) => Promise<T>,
  { onSaved, onFailed }: AutoSaveEvents,
): AutoSave<T> {
  const [value, setValue] = useState<T | null>(null);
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
      queue.current = queue.current.then(async () => {
        try {
          const stored = await save(next);
          kept.current = stored;
          if (turn === latest.current) setValue(stored);
          onSaved(control);
        } catch (error) {
          if (turn === latest.current) setValue(kept.current);
          onFailed(control, error);
        }
      });
    },
    [save, onSaved, onFailed],
  );

  return { value, load, change };
}
