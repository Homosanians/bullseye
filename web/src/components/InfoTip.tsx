import {
  autoUpdate,
  flip,
  FloatingPortal,
  offset,
  shift,
  size,
  useFloating,
} from '@floating-ui/react';
import { Info, type LucideIcon } from 'lucide-react';
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './InfoTip.module.css';

export interface InfoTipProps {
  /** What the tip is about, for the button's name: "More about Total days". */
  about: string;
  /** One or more short paragraphs. Plain text: a tip holds no links or controls. */
  children: ReactNode;
  /** The side it prefers: above the button (default) or below it. It flips where there is no room. */
  placement?: 'top' | 'bottom';
  /** `center` (default) over the button, or `start`: from the button's left edge. */
  align?: 'center' | 'start';
  className?: string;
  /**
   * A visible mark instead of the (i): a glyph and a few words (`Alert`), in the warning colour.
   * The button's name is then `buttonLabel`, which must start with those words.
   */
  badge?: {
    icon: LucideIcon;
    text: string;
    compact?: boolean;
    /**
     * With `compact`, on touch: the glyph keeps its 20 px place and its 44 px target lies 12 px over
     * each side. Only where the host leaves those 12 px free (the Devices phone rows).
     */
    keepPlace?: boolean;
  };
  /**
   * Words instead of the (i), in the surrounding text's colour and size (a band's label on the
   * time scroller, whose details it opens). The button's name is then `buttonLabel`, which must
   * start with the words.
   */
  text?: string;
  buttonLabel?: string;
  /**
   * No mark at all: the button covers its positioned parent, which is the thing explained (a box
   * on a replay's picture, whose reason it opens on hover or a tap). The button's name is then
   * `buttonLabel`.
   */
  area?: boolean;
}

/** How long the tip stays after the pointer leaves, so it can cross to the tip (WCAG 1.4.13). */
export const TIP_CLOSE_DELAY_MS = 200;

/** The gap between the button and the tip: `--space-2`. */
const TIP_GAP_PX = 8;
/** The least room kept between the tip and the screen's edges: `--space-4`. */
const TIP_EDGE_PX = 16;

/**
 * The (i) after a label. A real button, so it is reached by Tab. The tip opens while the button
 * or the tip itself is hovered, while the button has the focus, and after a click or tap (which
 * toggles it: Safari does not focus a button on a click). It closes on Escape, on a second click,
 * on a press elsewhere, and a moment after the pointer and the focus have left. The tip is the
 * button's description (`aria-describedby`).
 *
 * Closed, the tip stays beside the button, not displayed: the description is always there and a
 * closed tip takes no room. Open, the same tip is drawn at the page's top level (a portal in
 * `<body>`) and placed against the screen by Floating UI, so no panel that clips or scrolls can
 * cut it and no narrow column can narrow it: it takes the preferred side, flips where there is no
 * room, shifts to stay 16 px inside the screen, and follows a scroll or a resize.
 */
export function InfoTip({
  about,
  children,
  placement = 'top',
  align = 'center',
  className,
  badge,
  text,
  buttonLabel,
  area = false,
}: InfoTipProps) {
  const tipId = useId();
  const wrap = useRef<HTMLSpanElement>(null);
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const [pinned, setPinned] = useState(false);
  const [dismissed, setDismissed] = useState(false);
  const leaveTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  // Whether a click had pinned the tip when the press began: a second click then closes it.
  const pinnedAtPress = useRef(false);
  const open = (hovered || focused || pinned) && !dismissed;

  // The button and the open tip, as state: Floating UI places the one against the other.
  const [anchor, setAnchor] = useState<HTMLButtonElement | null>(null);
  const [box, setBox] = useState<HTMLSpanElement | null>(null);

  const floating = useFloating({
    open,
    elements: { reference: anchor, floating: box },
    placement: align === 'start' ? `${placement}-start` : placement,
    strategy: 'fixed',
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(TIP_GAP_PX),
      flip({ padding: TIP_EDGE_PX }),
      shift({ padding: TIP_EDGE_PX }),
      // Never taller than the room on its side: a long tip scrolls inside.
      size({
        padding: TIP_EDGE_PX,
        apply({ availableHeight, elements }) {
          elements.floating.style.setProperty(
            '--tip-room',
            `${String(Math.max(0, Math.floor(availableHeight)))}px`,
          );
        },
      }),
    ],
  });
  const side = floating.placement.startsWith('bottom') ? 'bottom' : 'top';

  useEffect(
    () => () => {
      clearTimeout(leaveTimer.current);
    },
    [],
  );

  // A press elsewhere lets go of a tip opened by a click. The open tip is in a portal, outside
  // the wrap, so a press on it is checked apart.
  useEffect(() => {
    if (!pinned) return;
    function onPointerDown(event: PointerEvent) {
      const target = event.target as Node;
      if (!wrap.current?.contains(target) && !box?.contains(target)) {
        setPinned(false);
      }
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
    };
  }, [pinned, box]);

  return (
    // Pointer events only open and close the tip; the button inside is the control. React passes
    // them through the portal, so the open tip counts as inside the wrap.
    <span
      ref={wrap}
      className={cx(styles.wrap, area && styles.areaWrap, className)}
      onPointerEnter={(event) => {
        // A touch has no hover: a tap toggles the tip instead.
        if (event.pointerType === 'touch') return;
        clearTimeout(leaveTimer.current);
        if (!hovered && !focused && !pinned) setDismissed(false);
        setHovered(true);
      }}
      onPointerLeave={(event) => {
        if (event.pointerType === 'touch') return;
        clearTimeout(leaveTimer.current);
        leaveTimer.current = setTimeout(() => {
          setHovered(false);
        }, TIP_CLOSE_DELAY_MS);
      }}
    >
      <button
        ref={setAnchor}
        type="button"
        className={cx(
          styles.button,
          badge && styles.badge,
          badge?.compact && styles.badgeCompact,
          badge?.compact && badge.keepPlace && styles.badgeKeepsPlace,
          text !== undefined && styles.text,
          area && styles.area,
        )}
        aria-label={buttonLabel ?? `More about ${about}`}
        aria-describedby={tipId}
        onPointerDown={() => {
          pinnedAtPress.current = pinned;
        }}
        onClick={(event) => {
          // A click pins the tip, also one the hover had opened; a second click lets go. A click
          // from the keyboard (Enter, Space) has no press before it: it toggles what is shown.
          const wasOpen = event.detail === 0 ? open : pinnedAtPress.current;
          if (wasOpen) {
            setPinned(false);
            setDismissed(true);
          } else {
            setPinned(true);
            setDismissed(false);
          }
        }}
        onFocus={() => {
          if (!hovered && !pinned) setDismissed(false);
          setFocused(true);
        }}
        onBlur={() => {
          setFocused(false);
          setPinned(false);
        }}
        onKeyDown={(event) => {
          if (event.key === 'Escape' && open) {
            // Closes the tip only: a dialog or panel around it stays open.
            event.preventDefault();
            event.stopPropagation();
            setPinned(false);
            setDismissed(true);
          }
        }}
      >
        {area ? null : text === undefined ? (
          <>
            <Icon icon={badge?.icon ?? Info} size="sm" />
            {badge && !badge.compact && <span>{badge.text}</span>}
          </>
        ) : (
          text
        )}
      </button>
      {open ? (
        // Made only while open: a portal made before a modal opens would be made inert by it.
        <FloatingPortal>
          {/* The placed box holds the hover bridge, which the tip's own scroll would clip. */}
          <span
            ref={setBox}
            className={styles.float}
            style={{
              ...floating.floatingStyles,
              // Not shown until placed, so it never flashes at the screen's corner.
              visibility: floating.isPositioned ? undefined : 'hidden',
            }}
            // The side it took, for the hover bridge over the gap to the button.
            data-side={side}
          >
            <span id={tipId} role="tooltip" className={styles.tip} data-open="">
              {children}
            </span>
          </span>
        </FloatingPortal>
      ) : (
        <span id={tipId} role="tooltip" className={styles.tip}>
          {children}
        </span>
      )}
    </span>
  );
}
