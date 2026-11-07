import { useState, type AnimationEvent } from 'react';
import styles from './busyDelay.module.css';

/**
 * Loading lives on the control (README rule 24): what is on screen stays, and
 * a control that started a wait turns busy only once the wait has run past --motion-busy-delay,
 * so a quick answer never flickers a spinner. `waiting` is whether the answer is still to come;
 * `busy` turns true after the delay and false with the answer. Spread `timer` on the control's
 * element: a CSS animation as long as the token times it (as `saveFailure` times its mark).
 */
export function useBusyAfterDelay(waiting: boolean): {
  busy: boolean;
  timer: { className?: string; onAnimationEnd?: (event: AnimationEvent) => void };
} {
  const [late, setLate] = useState(false);
  const [timed, setTimed] = useState(waiting);
  // A new wait starts the delay again.
  if (timed !== waiting) {
    setTimed(waiting);
    setLate(false);
  }
  if (!waiting || late) return { busy: waiting && late, timer: {} };
  return {
    busy: false,
    timer: {
      className: styles.busyDelay,
      onAnimationEnd: (event) => {
        if (event.target === event.currentTarget) setLate(true);
      },
    },
  };
}
