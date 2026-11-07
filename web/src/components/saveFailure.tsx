import { useCallback, useState, type AnimationEvent, type ReactNode } from 'react';
import { Status } from './Status';
import styles from './saveFailure.module.css';

/**
 * A control's own save failed (README rule 23): it went back to its old value,
 * and this says why. Pass it to the control (`SegmentedControl`, `Switch`, `Select` `saveFailure`).
 */
export interface SaveFailure {
  /** Why, in the box's words: on the control's tooltip and in its description. */
  reason: string;
  /** The mark has been shown long enough (--motion-save-failed): drop it. */
  onEnd: () => void;
}

/**
 * What a control with a failed save takes on its focusable element: its error ring (the caller
 * sets `aria-invalid` and its `invalid` class), the reason as tooltip and description, and the
 * timer of the mark, a CSS animation as long as --motion-save-failed.
 */
export function saveFailureProps(failure: SaveFailure | null | undefined) {
  if (!failure) return {};
  return {
    title: failure.reason,
    'aria-description': failure.reason,
    'data-save-failed': '',
    onAnimationEnd: (event: AnimationEvent) => {
      if (event.target === event.currentTarget) failure.onEnd();
    },
  };
}

/** The class that times a failed save's mark: join it to the control's own classes. */
export const SAVE_FAILED_CLASS = styles.saveFailed;

/**
 * The failed saves of the controls of one place, by key (a setting's path). `fail` marks a control
 * and announces it once in a hidden region (render `announcer`); `succeed` (its next save that
 * took) and the end of the mark's time clear it. Never a visible line.
 */
export function useSaveFailures(): {
  fail: (key: string, label: string, reason: string) => void;
  succeed: (key: string) => void;
  of: (key: string) => SaveFailure | null;
  announcer: ReactNode;
} {
  const [failures, setFailures] = useState<Readonly<Record<string, string>>>({});
  const [said, setSaid] = useState<string | null>(null);
  const succeed = useCallback((key: string) => {
    setFailures((now) => {
      if (!(key in now)) return now;
      return Object.fromEntries(Object.entries(now).filter(([one]) => one !== key));
    });
    setSaid(null);
  }, []);
  const fail = useCallback((key: string, label: string, reason: string) => {
    setFailures((now) => ({ ...now, [key]: reason }));
    setSaid(`${label} was not changed. ${reason}`);
  }, []);
  const of = (key: string): SaveFailure | null => {
    const reason = failures[key];
    return reason === undefined
      ? null
      : {
          reason,
          onEnd: () => {
            succeed(key);
          },
        };
  };
  return {
    fail,
    succeed,
    of,
    announcer: (
      <Status as="span" className="sr-only">
        {said}
      </Status>
    ),
  };
}
