import { useEffect, type RefObject } from 'react';

/**
 * Whether `target` is in `root`, or in a popup a button in `root` opened: a `Popover` is drawn
 * at the page's top level, outside its button's element, and its button's `aria-controls` names
 * it. A popup of a popup in `root` (Help in the tray of "⋯") counts too.
 */
function isInside(root: HTMLElement, target: Node): boolean {
  if (root.contains(target)) return true;
  const start = target instanceof Element ? target : target.parentElement;
  const box = start?.closest('[data-popover]');
  if (!box?.id) return false;
  for (const button of root.querySelectorAll('[aria-controls]')) {
    if (button.getAttribute('aria-controls') === box.id) return true;
  }
  return false;
}

/**
 * While `open`, Escape, a press outside and the focus moving outside `root` call `close`. The argument says whether the
 * key did it, so the caller can give the focus back to the control that opened the popup. A press or the focus in a
 * `Popover` opened from `root` is inside.
 */
export function useDismiss(
  open: boolean,
  root: RefObject<HTMLElement | null>,
  close: (byKeyboard: boolean) => void,
): void {
  useEffect(() => {
    if (!open) return;
    const outside = (target: EventTarget | null) => {
      const element = root.current;
      return target instanceof Node && (element === null || !isInside(element, target));
    };
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      // An open list in the popup (a Select's) takes this Escape itself: the popup stays.
      const target = event.target;
      if (
        target instanceof Element &&
        target.getAttribute('role') === 'combobox' &&
        target.getAttribute('aria-expanded') === 'true'
      ) {
        return;
      }
      // The Escape that closes a popup goes no further: the view around it must not leave.
      event.preventDefault();
      event.stopPropagation();
      close(true);
    };
    const onPointer = (event: PointerEvent) => {
      if (outside(event.target)) close(false);
    };
    // The focus moved to something outside, such as by Tab: the popup is left behind.
    const onFocus = (event: FocusEvent) => {
      if (outside(event.target)) close(false);
    };
    document.addEventListener('keydown', onKey, true);
    document.addEventListener('focusin', onFocus);
    document.addEventListener('pointerdown', onPointer);
    return () => {
      document.removeEventListener('keydown', onKey, true);
      document.removeEventListener('focusin', onFocus);
      document.removeEventListener('pointerdown', onPointer);
    };
  }, [open, root, close]);
}
