import { useEffect, useState, type RefObject } from 'react';

/** Controls that fade stay this long after the last touch. */
export const IDLE_MS = 4000;

/**
 * Whether nothing has touched `area` for `delayMs`, while `enabled`: a press, a move or a key
 * inside it (or the focus coming into it) is a touch. For controls that lie over a picture and
 * fade while it is watched, as on a phone held sideways. Never idle while disabled.
 */
export function useIdle(
  area: RefObject<HTMLElement | null>,
  enabled: boolean,
  delayMs: number = IDLE_MS,
): boolean {
  const [idle, setIdle] = useState(false);
  useEffect(() => {
    const element = area.current;
    if (!enabled || !element) return;
    let timer = setTimeout(() => {
      setIdle(true);
    }, delayMs);
    const touched = () => {
      clearTimeout(timer);
      setIdle(false);
      timer = setTimeout(() => {
        setIdle(true);
      }, delayMs);
    };
    const events = ['pointerdown', 'pointermove', 'keydown', 'focusin'] as const;
    for (const name of events) element.addEventListener(name, touched, { passive: true });
    return () => {
      clearTimeout(timer);
      for (const name of events) element.removeEventListener(name, touched);
      setIdle(false);
    };
  }, [area, enabled, delayMs]);
  return enabled && idle;
}
