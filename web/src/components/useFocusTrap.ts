import { useEffect, useLayoutEffect, useRef, type RefObject } from 'react';

export const FOCUSABLE =
  'a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex]:not([tabindex="-1"])';

/**
 * The elements Tab stops at: focusable, drawn, and not taken out of the order with tabindex -1. An
 * element that is not drawn (`hidden`, inside a `hidden` one, or with no box, such as a hidden file
 * picker) is never a stop: the focus would go nowhere the eye can follow.
 */
function stops(element: HTMLElement): HTMLElement[] {
  return Array.from(element.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(
    (target) =>
      target.getAttribute('tabindex') !== '-1' && isDrawn(target) && !skippedByTab(target, element),
  );
}

/**
 * Whether an element is drawn: not `hidden` itself or under a `hidden` ancestor, and with a box. The
 * browser's own `checkVisibility` says so where it exists; where it does not (a test's DOM, which
 * lays nothing out and gives no element a box), the `hidden` attribute alone decides.
 */
export function isDrawn(target: HTMLElement): boolean {
  if (target.hidden || target.closest('[hidden]') !== null) return false;
  if (typeof target.checkVisibility === 'function') {
    return target.checkVisibility() && target.getClientRects().length > 0;
  }
  return true;
}

/** The text field types: the first of them in a layer takes the focus before its buttons and (i) tips. */
const TEXT_FIELDS = new Set(['text', 'search', 'email', 'number', 'password', 'url', 'tel', '']);

function isTextField(target: HTMLElement): boolean {
  return (
    target instanceof HTMLTextAreaElement ||
    (target instanceof HTMLInputElement && TEXT_FIELDS.has(target.getAttribute('type') ?? ''))
  );
}

/**
 * Where the focus starts in a layer: its first visible text field, so typing goes where the person
 * expects and never into an (i) tip; else its first stop that is not a close button.
 */
export function firstFocus(element: HTMLElement): HTMLElement | undefined {
  const candidates = stops(element).filter(
    (target) => !target.hasAttribute('data-trap-skip') && !target.hasAttribute('data-modal-close'),
  );
  return candidates.find(isTextField) ?? candidates[0];
}

/**
 * A radio that Tab does not stop at: in a group with a checked radio only that one is a stop (the
 * arrow keys move within the group), so the first and last stops are the ones Tab really reaches.
 */
function skippedByTab(target: HTMLElement, within: HTMLElement): boolean {
  if (!(target instanceof HTMLInputElement) || target.type !== 'radio' || target.checked) {
    return false;
  }
  if (target.name === '') return false;
  return Array.from(within.querySelectorAll<HTMLInputElement>('input[type="radio"]')).some(
    (other) => other.name === target.name && other.checked,
  );
}

/** The open layers, innermost last: only the innermost one answers Escape and Tab. */
const open: { look: () => void }[] = [];
/** How the page scrolled before the first of them opened: they may close in any order. */
let scrolled = '';

export interface FocusTrapOptions {
  /** Called on Escape. */
  onEscape: () => void;
  /**
   * Where the focus goes when the trap starts. `content` (default): the first visible text field,
   * else the first focusable element that is not marked `data-trap-skip` (a close button);
   * `container`: the container itself. When the layer's content changes (a dialog's next step) and
   * the focused element went with it (the focus fell to `<body>`), the focus moves in again the same way.
   * A focused control that is only switched off leaves it to the container, and has it again once it is on.
   */
  initialFocus?: 'content' | 'container';
}

/**
 * Makes a portalled layer (a dialog, a side panel) modal while it is mounted: everything else
 * in `<body>` is `inert` and the page does not scroll; the focus moves in, Tab stays inside,
 * Escape calls `onEscape`, and the focus returns to where it was when the layer goes.
 *
 * `layer` is the portal's root: a direct child of `<body>`, or of the element in full screen; `container`
 * is the element inside it that holds the focusable content.
 */
export function useFocusTrap(
  layer: RefObject<HTMLElement | null>,
  container: RefObject<HTMLElement | null>,
  { onEscape, initialFocus = 'content' }: FocusTrapOptions,
) {
  const escape = useRef(onEscape);
  const startOn = useRef(initialFocus);

  useEffect(() => {
    escape.current = onEscape;
  });

  // A layout effect: the focus moves in during the commit that shows the layer, before the first paint,
  // so a key pressed at once goes to the layer and not to the page behind it.
  useLayoutEffect(() => {
    const previous = document.activeElement;
    const element = container.current;
    if (!element) return;
    const self: (typeof open)[number] = { look: () => undefined };
    open.push(self);

    // `inert` takes the page behind out of the Tab order, the pointer's reach and the
    // accessibility tree; the Tab handling below stays for browsers without `inert`. A layer drawn
    // inside the element in full screen (a `BottomSheet` there) makes the siblings inert at each
    // level up to `<body>`, never the elements that hold it.
    // A layer that opens in the same moment as the one under it was just made inert by that one.
    layer.current?.removeAttribute('inert');
    const behind: Element[] = [];
    for (let at = layer.current; at !== null && at !== document.body; at = at.parentElement) {
      const parent: HTMLElement | null = at.parentElement;
      if (parent === null) break;
      for (const sibling of Array.from(parent.children)) {
        if (sibling !== at && !sibling.hasAttribute('inert')) behind.push(sibling);
      }
    }
    for (const sibling of behind) sibling.setAttribute('inert', '');
    if (open.length === 1) scrolled = document.body.style.overflow;
    document.body.style.overflow = 'hidden';

    const focusIn = () => {
      (startOn.current === 'container' ? element : (firstFocus(element) ?? element)).focus();
    };

    // Where a focus that has left a control is going. The browser leaves the old control, then runs
    // what that changed (an (i) tip closes), and only then focuses the new one: in between the
    // focus is on <body>, and is not lost.
    let goingTo: EventTarget | null = null;
    let recheck: ReturnType<typeof setTimeout> | undefined;
    const onFocusOut = (event: globalThis.FocusEvent) => {
      goingTo = event.relatedTarget;
    };
    // The control that had the focus last, and the same one while the layer holds the focus for it.
    let last: HTMLElement | null = null;
    let heldFor: HTMLElement | null = null;
    // Whether the focus went to a layer over this one, and has not been back since.
    let away = false;
    const onFocusIn = ({ target }: globalThis.FocusEvent) => {
      goingTo = null;
      // A layer over this one has the focus: this one keeps its own control for when that layer goes.
      away = open[open.length - 1] !== self;
      if (away || target === element) return;
      heldFor = null;
      last = target instanceof HTMLElement && element.contains(target) ? target : null;
    };
    element.addEventListener('focusout', onFocusOut);
    document.addEventListener('focusin', onFocusIn);
    // Heard by the listeners above: the control the layer opens on may be the one that is switched off.
    focusIn();

    // A step that replaces the focused control (a dialog's next page) drops the focus to <body>: it
    // comes back in, never left behind the dialog. A control that is switched off, often by its own
    // press, loses it too, in some browsers at once and in others later: the layer itself holds it
    // until the control is on again, as the next Enter would press whatever else had it.
    const bringBack = () => {
      if (open[open.length - 1] !== self) return;
      const active = document.activeElement;
      const nowhere = active === null || active === document.body;
      if (heldFor !== null && (nowhere || active === element)) {
        const control = heldFor;
        if (element.contains(control) && control.matches(':disabled')) {
          if (nowhere) element.focus({ preventScroll: true });
          return;
        }
        heldFor = null;
        if (element.contains(control)) control.focus({ preventScroll: true });
        else focusIn();
        return;
      }
      // Only a lost focus: one in a list the layer opened (a select's, portalled) stays where it is.
      const off = active === last && last !== null && last.matches(':disabled');
      if (!nowhere && !off) return;
      if (last !== null && element.contains(last) && last.matches(':disabled')) {
        heldFor = last;
        element.focus({ preventScroll: true });
        return;
      }
      if (goingTo !== null) {
        // Looked at again once it has had the time to arrive.
        goingTo = null;
        clearTimeout(recheck);
        recheck = setTimeout(bringBack, 0);
        return;
      }
      // The layer that was over this one is gone, and its opener was still off as it gave the focus back.
      if (away && last !== null && element.contains(last) && isDrawn(last)) {
        last.focus({ preventScroll: true });
        if (document.activeElement === last) return;
      }
      focusIn();
    };
    self.look = bringBack;
    const watch = typeof MutationObserver === 'function' ? new MutationObserver(bringBack) : null;
    watch?.observe(element, {
      childList: true,
      subtree: true,
      attributes: true,
      attributeFilter: ['disabled'],
    });

    function onKeyDown(event: KeyboardEvent) {
      if (!element || open[open.length - 1] !== self) return;
      if (event.key === 'Escape') {
        // The Escape that closes a layer goes no further: the view around it must not leave.
        event.preventDefault();
        event.stopPropagation();
        escape.current();
        return;
      }
      if (event.key !== 'Tab') return;

      const focusable = stops(element);
      const firstStop = focusable[0];
      const lastStop = focusable[focusable.length - 1];
      if (!firstStop || !lastStop) {
        event.preventDefault();
        return;
      }
      const active = document.activeElement;
      if (
        event.shiftKey &&
        (active === firstStop || active === element || !element.contains(active))
      ) {
        event.preventDefault();
        lastStop.focus();
      } else if (!event.shiftKey && (active === lastStop || !element.contains(active))) {
        event.preventDefault();
        firstStop.focus();
      }
    }

    // Before anything on the page below sees it: the Escape that closes a layer is handled, so
    // that the view around the layer (which leaves on an Escape nobody handled) stays.
    function onKeyDownFirst(event: KeyboardEvent) {
      if (event.key === 'Escape' && open[open.length - 1] === self) event.preventDefault();
    }

    document.addEventListener('keydown', onKeyDownFirst, true);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDownFirst, true);
      document.removeEventListener('keydown', onKeyDown);
      watch?.disconnect();
      clearTimeout(recheck);
      element.removeEventListener('focusout', onFocusOut);
      document.removeEventListener('focusin', onFocusIn);
      open.splice(open.indexOf(self), 1);
      for (const sibling of behind) sibling.removeAttribute('inert');
      if (open.length === 0) document.body.style.overflow = scrolled;
      // After `inert` is gone: an inert element cannot take the focus.
      if (previous instanceof HTMLElement) previous.focus();
      // The control that opened this layer may be off, and take no focus: then the layer under this one
      // holds it, as soon as the page is as this change leaves it.
      queueMicrotask(() => {
        open[open.length - 1]?.look();
      });
    };
    // The trap starts once, when the layer mounts.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
}
