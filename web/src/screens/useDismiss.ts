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
      if (event.key === 'Escape') close(true);
    };
    const onPointer = (event: PointerEvent) => {
      if (event.target instanceof Node && !root.current?.contains(event.target)) close(false);
    };
    // The focus moved to something outside, such as by Tab: the popup is left behind.
    const onFocus = (event: FocusEvent) => {
      if (event.target instanceof Node && !root.current?.contains(event.target)) close(false);
    };
    document.addEventListener('keydown', onKey);
    document.addEventListener('focusin', onFocus);
    document.addEventListener('pointerdown', onPointer);
    return () => {
      document.removeEventListener('keydown', onKey);
      document.removeEventListener('focusin', onFocus);
      document.removeEventListener('pointerdown', onPointer);
    };
  }, [open, root, close]);
}

/**
 * While `open`, Escape closes the popup and goes no further: the view around it (which leaves
 * on Escape) never sees the key. Listens before everything else, so it holds wherever the
 * focus is, in the popup or not.
 */
export function useEscapeFirst(open: boolean, close: (byKeyboard: boolean) => void): void {
  useEffect(() => {
    if (!open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      close(true);
    };
    document.addEventListener('keydown', onKey, true);
    return () => {
      document.removeEventListener('keydown', onKey, true);
    };
  }, [open, close]);
}
