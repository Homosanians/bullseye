import { useLayoutEffect, useRef, useState } from 'react';
import filters from '../../filters/filters.module.css';

/**
 * The filter editor is one, and its place is another on every width: the middle column of a wide
 * screen, a dialog, a tablet's Filters sheet. Drawn in each place, a tablet that is turned would
 * start it afresh and drop the draft with everything the cards hold. So it is drawn into one element
 * that is made once (a portal), and the place on screen takes that element in.
 */
export function useEditorHost(): HTMLElement {
  const [host] = useState(() => {
    const made = document.createElement('div');
    made.className = filters.filtersPlace ?? '';
    return made;
  });
  // The field with the focus, kept over a move: an element that leaves the page loses it. One the
  // person left is forgotten as soon as that is over; a move is done before.
  const focused = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    const onFocusIn = (event: FocusEvent) => {
      focused.current = event.target instanceof HTMLElement ? event.target : null;
    };
    const onFocusOut = () => {
      queueMicrotask(() => {
        if (!host.contains(document.activeElement)) focused.current = null;
      });
    };
    host.addEventListener('focusin', onFocusIn);
    host.addEventListener('focusout', onFocusOut);
    return () => {
      host.removeEventListener('focusin', onFocusIn);
      host.removeEventListener('focusout', onFocusOut);
    };
  }, [host]);
  // After the place took it in, and after a dialog that opens has taken the focus.
  useLayoutEffect(() => {
    const field = focused.current;
    if (field === null || !host.isConnected || !host.contains(field)) return;
    if (field !== document.activeElement) field.focus();
  });
  return host;
}

/** A place the editor can stand in: it holds the editor's element while it is on screen. */
export function EditorPlace({ host }: { host: HTMLElement }) {
  const place = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    place.current?.appendChild(host);
    return () => {
      host.remove();
    };
  }, [host]);
  return <div ref={place} className={filters.filtersPlace} />;
}
