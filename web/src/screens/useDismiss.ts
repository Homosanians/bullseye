import { useEffect, type RefObject } from 'react';

/**
 * While `open`, Escape, a press outside and the focus moving outside `root` call `close`. The argument says whether the
 * key did it, so the caller can give the focus back to the control that opened the popup.
 */
export function useDismiss(
  open: boolean,
  root: RefObject<HTMLElement | null>,
  close: (byKeyboard: boolean) => void,
): void {
  useEffect(() => {
    if (!open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      // The Escape that closes a popup goes no further: the view around it must not leave.
      event.preventDefault();
      event.stopPropagation();
      close(true);
    };
    // A press inside on something that takes no focus (a segment's label, the tray's padding)
    // moves the focus to the nearest focusable thing around it, which can be outside `root`
    // (the camera grid): that is no leaving, and the press goes on to choose what it is on.
    let pressedInside = false;
    const onPointer = (event: PointerEvent) => {
      pressedInside = event.target instanceof Node && root.current?.contains(event.target) === true;
      if (!pressedInside) close(false);
    };
    const onRelease = () => {
      pressedInside = false;
    };
    // The focus moved to something outside, such as by Tab: the popup is left behind.
    const onFocus = (event: FocusEvent) => {
      if (pressedInside) return;
      if (event.target instanceof Node && !root.current?.contains(event.target)) close(false);
    };
    document.addEventListener('keydown', onKey, true);
    document.addEventListener('focusin', onFocus);
    document.addEventListener('pointerdown', onPointer);
    document.addEventListener('pointerup', onRelease);
    document.addEventListener('pointercancel', onRelease);
    return () => {
      document.removeEventListener('keydown', onKey, true);
      document.removeEventListener('focusin', onFocus);
      document.removeEventListener('pointerdown', onPointer);
      document.removeEventListener('pointerup', onRelease);
      document.removeEventListener('pointercancel', onRelease);
    };
  }, [open, root, close]);
}
