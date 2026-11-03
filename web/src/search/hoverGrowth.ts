import type { FocusEvent, PointerEvent } from 'react';
import { fitGrowth } from './growFit';
import grow from './hoverGrowth.module.css';

/*
 * The one rule by which an event's picture grows under the pointer or the focus (owner,
 * 2026-11-03: "I want snapshot to expand like in search"): Search's cards and rows and the
 * Detections rows. The style sheet (`hoverGrowth.module.css`) says what grows and when; these
 * handlers fit it to the visible box of the list that scrolls it first (`fitGrowth`), so that a
 * grown picture is never cut off by the list's edges and never makes it scroll.
 */

/** The classes of the rule: put on the picture, its result and the list item around them. */
export const hoverGrowth = grow;

/** The picture that grows inside `host`: the element with the rule's picture class. */
function pictureIn(host: HTMLElement): HTMLElement | null {
  return host.querySelector<HTMLElement>(`.${grow.hoverGrowPicture}`);
}

/**
 * The handlers of a result (the button that holds the picture): fitted as the pointer comes in,
 * or once the focus has scrolled the result into view.
 */
export const growHandlers = {
  onPointerEnter(pointer: PointerEvent<HTMLElement>) {
    fitGrowth(pictureIn(pointer.currentTarget));
  },
  onFocus(focus: FocusEvent<HTMLElement>) {
    const host = focus.currentTarget;
    requestAnimationFrame(() => {
      fitGrowth(pictureIn(host));
    });
  },
};
