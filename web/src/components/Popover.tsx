import {
  autoUpdate,
  flip,
  FloatingPortal,
  offset,
  shift,
  size,
  useFloating,
  type Placement,
} from '@floating-ui/react';
import { useState, type HTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './Popover.module.css';

/** The gap between the button and its popover: `--space-2`. */
const POPOVER_GAP_PX = 8;
/** The least room kept between the popover and the screen's edges: `--space-2`, as the tray of "⋯". */
const POPOVER_EDGE_PX = 8;

export interface PopoverProps extends Omit<HTMLAttributes<HTMLElement>, 'style'> {
  /** The button that opened it, which it is placed against. Its `aria-controls` names this box's `id`. */
  anchor: HTMLElement | null;
  /** The id the button's `aria-controls` names: a press or the focus in the box counts as in the button's popup (`useDismiss`). */
  id: string;
  /** The side and end it prefers (default `top-end`: above the button, its right edges in line). It flips where there is no room. */
  placement?: Placement;
  /**
   * Tab past its last control, or Shift+Tab before its first: the box is in a portal at the
   * page's end, so the focus would leave for the end of the page. The caller closes it and gives
   * the focus back to its button (a popup that holds controls).
   */
  onTabOut?: () => void;
  children: ReactNode;
}

/** What Tab can reach inside a box. */
const TABBABLE =
  'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

/**
 * The box of a popup that a button opens (it never overflows the screen and is
 * sized to its content). Render it only
 * while open. It is drawn at the page's top level (a portal in `<body>`, or in the element in
 * full screen) and placed against its button by Floating UI, so no panel that clips or scrolls
 * can cut it and no narrow tray can narrow it: it takes the preferred side, flips where there is
 * no room, shifts to stay `--space-2` inside the screen, is never wider than the screen less
 * those margins, scrolls inside itself when taller than the room on its side, and follows a
 * scroll or a resize. Its look (surface, padding, width) is the caller's class.
 *
 * A box in a portal is outside its button's element: `useDismiss` counts a press or the focus in
 * it as inside through the button's `aria-controls`. Its controls are not in the page's Tab order
 * after the button, so a popup that holds controls needs its focus handled before it moves here.
 */
export function Popover({
  anchor,
  id,
  placement = 'top-end',
  onTabOut,
  className,
  children,
  onKeyDown,
  ...rest
}: PopoverProps) {
  const [box, setBox] = useState<HTMLElement | null>(null);
  const floating = useFloating({
    open: true,
    elements: { reference: anchor, floating: box },
    placement,
    strategy: 'fixed',
    // Placed by top and left, never a transform: a transform would make the box the frame of every
    // fixed child, and a Select's list inside it would be placed against the box, not the screen.
    transform: false,
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(POPOVER_GAP_PX),
      flip({ padding: POPOVER_EDGE_PX }),
      shift({ padding: POPOVER_EDGE_PX }),
      // Never taller than the room on its side: a long list scrolls inside.
      size({
        padding: POPOVER_EDGE_PX,
        apply({ availableHeight, elements }) {
          elements.floating.style.setProperty(
            '--popover-room',
            `${String(Math.max(0, Math.floor(availableHeight)))}px`,
          );
        },
      }),
    ],
  });
  // In full screen only the full-screen element is drawn: the box goes in it.
  const full = typeof document === 'undefined' ? null : document.fullscreenElement;
  const root =
    full instanceof HTMLElement && anchor !== null && full.contains(anchor) ? full : undefined;

  return (
    <FloatingPortal root={root}>
      {/* eslint-disable-next-line jsx-a11y/no-static-element-interactions -- the keys only watch Tab leaving the controls inside; the caller gives the box its role (dialog) */}
      <section
        ref={setBox}
        id={id}
        data-popover=""
        data-side={floating.placement.split('-')[0]}
        className={cx(styles.placedBox, className)}
        style={{
          ...floating.floatingStyles,
          // Not shown until placed, so it never flashes at the screen's corner.
          visibility: floating.isPositioned ? undefined : 'hidden',
        }}
        {...rest}
        onKeyDown={(event) => {
          onKeyDown?.(event);
          if (event.defaultPrevented || event.key !== 'Tab' || !onTabOut) return;
          const reachable = [...event.currentTarget.querySelectorAll<HTMLElement>(TABBABLE)];
          const edge = event.shiftKey ? reachable[0] : reachable[reachable.length - 1];
          // A radio group is one stop: the edge is any radio of its group.
          const target = event.target as HTMLElement;
          const atEdge =
            reachable.length === 0 ||
            target === edge ||
            (target instanceof HTMLInputElement &&
              target.type === 'radio' &&
              edge instanceof HTMLInputElement &&
              edge.type === 'radio' &&
              edge.name === target.name) ||
            (event.shiftKey && target === event.currentTarget.querySelector('[tabindex="-1"]'));
          if (!atEdge) return;
          event.preventDefault();
          onTabOut();
        }}
      >
        {children}
      </section>
    </FloatingPortal>
  );
}
