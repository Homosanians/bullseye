import { useState, type MouseEvent } from 'react';

/*
 * A dialog opens under the finger: on a phone a question rises from the bottom, where the button that asked it was. The second half
 * of a double-click or a double-tap then lands on the dialog, and was not meant for it. A mouse counts its clicks (`detail`), a
 * finger's taps each count as a first one, so the place and the time of the press that opened the dialog are kept too.
 */

/** Longer than the two presses of a double-click or a double-tap begin apart, and shorter than it takes to read a question. */
const SECOND_PRESS_MS = 500;
/** A finger's second tap is not quite where the first was; as far as a target is wide (`--size-touch`). */
const SAME_PLACE_PX = 44;

interface Press {
  x: number;
  y: number;
  at: number;
}

let last: Press | null = null;

if (typeof document !== 'undefined') {
  document.addEventListener(
    'pointerdown',
    (event) => {
      last = { x: event.clientX, y: event.clientY, at: event.timeStamp };
    },
    { capture: true, passive: true },
  );
}

/**
 * Says of a press on a dialog whether it is the second half of the one that opened it. What counts is how soon it began, not when it
 * ended: a slow double-tap is one too. A key's press never is: it has no place.
 */
export function useOpeningPress(): (event: MouseEvent) => boolean {
  const [opening] = useState(() => last);
  return (event) => {
    if (opening === null) return false;
    const press =
      last !== null && last !== opening
        ? last
        : { x: event.clientX, y: event.clientY, at: event.timeStamp };
    if (press.at - opening.at >= SECOND_PRESS_MS) return false;
    if (event.detail > 1) return true;
    if (event.clientX === 0 && event.clientY === 0) return false;
    return Math.hypot(press.x - opening.x, press.y - opening.y) < SAME_PLACE_PX;
  };
}
