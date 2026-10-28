import { ChartNoAxesGantt, X } from 'lucide-react';
import {
  useEffect,
  useId,
  useRef,
  useState,
  type PointerEvent,
  type ReactNode,
  type RefObject,
} from 'react';
import { createPortal } from 'react-dom';
import { Icon } from '../../components/Icon';
import { useFocusTrap } from '../../components/useFocusTrap';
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
  /**
   * The grid's time scroller. `afterPick` is for its pick: in the sheet a time picked (a tap, or
   * a handle let go) puts the sheet away, so that the grid and its Back to live are in full view.
   * A drag of the scale picks nothing, so the sheet stays up while the scale is moved.
   */
  children: (afterPick: () => void) => ReactNode;
}

/** While mounted, the open sheet is modal: the page is inert, Tab stays in it, Escape shuts it. */
function SheetTrap({
  layer,
  panel,
  onEscape,
}: {
  layer: RefObject<HTMLElement | null>;
  panel: RefObject<HTMLElement | null>;
  onEscape: () => void;
}) {
  useFocusTrap(layer, panel, { onEscape, initialFocus: 'container' });
  return null;
}

/**
 * Where the Live grid keeps its time scroller. On a wide screen and on an upright tablet it is
 * drawn in place (a column beside the pictures, or a row above them). On a phone held upright
 * the owner wants the cameras alone, one column of them: the scroller is out of sight until the
 * "Timeline" button at the bottom slides it up as a sheet over the list. A tap above it, a swipe
 * down its top, Escape and its close button put it away; so does a time picked on it.
 *
 * The scroller stays mounted while the sheet is shut (in its portal, moved off the screen and
 * made inert): the grid's Playback reads the footage it loads. While open the sheet is modal (the
 * same focus trap as the dialogs), and the focus goes back to the button when it shuts.
 */
export function GridTimelineSheet({ sheet, children }: GridTimelineSheetProps) {
  const [open, setOpen] = useState(false);
  // Turned sideways (or wider) while open: the sheet is gone, and does not come back by itself.
  if (!sheet && open) setOpen(false);
  const titleId = useId();
  const layer = useRef<HTMLDivElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  const swipeFrom = useRef<number | null>(null);

  const close = () => {
    setOpen(false);
  };
  /**
   * A pick lands on the finger's lift; the click that follows it must not reach what the shut
   * sheet uncovers (the bar's Back to live): the sheet goes once that click has passed.
   */
  const [picks, setPicks] = useState(0);
  const closeAfterPick = () => {
    setPicks((count) => count + 1);
  };
  // A timer, so that it runs after the click; cleared if the sheet goes first (or another pick comes).
  useEffect(() => {
    if (picks === 0) return;
    const timer = window.setTimeout(() => {
      setOpen(false);
    }, 0);
    return () => {
      window.clearTimeout(timer);
    };
  }, [picks]);

  if (!sheet) {
    return (
      <div className={screens.gridScroller}>
        {children(() => {
          // Drawn in place: nothing to put away.
        })}
      </div>
    );
  }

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
      {createPortal(
        <div ref={layer} className={screens.timelineLayer}>
          {open && (
            // A tap above the sheet puts it away; Escape and the close button do the same for the keyboard.
            // eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/no-static-element-interactions
            <div className={screens.timelineScrim} data-testid="timeline-scrim" onClick={close} />
          )}
          <div
            ref={panel}
            className={screens.timelineSheet}
            role="dialog"
            aria-modal="true"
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
            {children(closeAfterPick)}
          </div>
          {open && <SheetTrap layer={layer} panel={panel} onEscape={close} />}
        </div>,
        document.body,
      )}
    </>
  );
}
