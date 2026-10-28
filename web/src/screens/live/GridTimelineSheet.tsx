import { ChartNoAxesGantt, X } from 'lucide-react';
import { useEffect, useId, useRef, useState, type PointerEvent, type ReactNode } from 'react';
import { Icon } from '../../components/Icon';
import { focusIsFree } from '../focusFree';
import screens from '../screens.module.css';

/** How far down a finger drags the sheet's top before letting go closes it. */
export const SWIPE_CLOSE_PX = 64;

/** Whether a drag down the sheet's top from `fromY` to `toY` closes it. */
export function swipeCloses(fromY: number, toY: number): boolean {
  return toY - fromY >= SWIPE_CLOSE_PX;
}

export interface GridTimelineSheetProps {
  /** On a phone held upright the scroller waits in a sheet; elsewhere it is drawn in place. */
  sheet: boolean;
  /** The grid's time scroller. */
  children: ReactNode;
}

/**
 * Where the Live grid keeps its time scroller. On a wide screen and on an upright tablet it is
 * drawn in place (a column beside the pictures, or a row above them). On a phone held upright
 * the owner wants the cameras alone, one column of them: the scroller is out of sight until the
 * "Timeline" button at the bottom slides it up as a sheet over the list. A tap above it, a swipe
 * down its top, Escape and its close button put it away.
 *
 * The scroller stays mounted while the sheet is shut (it is moved off the screen and made inert):
 * the grid's Playback reads the footage it loads, and a picked time goes on playing as before.
 */
export function GridTimelineSheet({ sheet, children }: GridTimelineSheetProps) {
  const [open, setOpen] = useState(false);
  const titleId = useId();
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const swipeFrom = useRef<number | null>(null);

  const close = () => {
    setOpen(false);
  };

  // Escape puts the sheet away, and the focus goes back to the button if it was in the sheet.
  useEffect(() => {
    if (!open) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape' || event.defaultPrevented) return;
      event.preventDefault();
      setOpen(false);
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
    };
  }, [open]);

  // Opened: the focus goes into the sheet. Shut: back to the button, if it was left in the sheet.
  const wasOpen = useRef(false);
  useEffect(() => {
    const was = wasOpen.current;
    wasOpen.current = open;
    if (open && !was) panel.current?.focus({ preventScroll: true });
    if (!open && was) {
      const active = document.activeElement;
      if (focusIsFree() || (active instanceof Node && panel.current?.contains(active))) {
        button.current?.focus({ preventScroll: true });
      }
    }
  }, [open]);

  if (!sheet) return <div className={screens.gridScroller}>{children}</div>;

  const onHeadDown = (event: PointerEvent<HTMLDivElement>) => {
    swipeFrom.current = event.clientY;
  };
  const onHeadUp = (event: PointerEvent<HTMLDivElement>) => {
    const from = swipeFrom.current;
    swipeFrom.current = null;
    if (from !== null && swipeCloses(from, event.clientY)) close();
  };

  return (
    <>
      <button
        ref={button}
        type="button"
        className={screens.timelineOpen}
        aria-haspopup="dialog"
        aria-expanded={open}
        onClick={() => {
          setOpen(true);
        }}
      >
        <Icon icon={ChartNoAxesGantt} size="sm" />
        Timeline
      </button>
      {open && (
        // A tap above the sheet puts it away; Escape and the close button do the same for the keyboard.
        // eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/no-static-element-interactions
        <div className={screens.timelineScrim} data-testid="timeline-scrim" onClick={close} />
      )}
      <div
        ref={panel}
        className={screens.timelineSheet}
        role="dialog"
        aria-labelledby={titleId}
        aria-hidden={open ? undefined : true}
        inert={!open}
        tabIndex={-1}
        data-open={open ? '' : undefined}
        data-testid="timeline-sheet"
      >
        <div
          className={screens.timelineHead}
          onPointerDown={onHeadDown}
          onPointerUp={onHeadUp}
          onPointerCancel={() => {
            swipeFrom.current = null;
          }}
        >
          <span className={screens.timelineGrip} aria-hidden="true" />
          <h2 id={titleId} className={screens.timelineTitle}>
            Timeline
          </h2>
          <button
            type="button"
            className={screens.timelineClose}
            aria-label="Close"
            onClick={close}
          >
            <Icon icon={X} size="sm" />
          </button>
        </div>
        {children}
      </div>
    </>
  );
}
