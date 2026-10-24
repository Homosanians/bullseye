import { Info, type LucideIcon } from 'lucide-react';
import {
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type CSSProperties,
  type ReactNode,
} from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './InfoTip.module.css';

export interface InfoTipProps {
  /** What the tip is about, for the button's name: "More about Total days". */
  about: string;
  /** One or more short paragraphs. Plain text: a tip holds no links or controls. */
  children: ReactNode;
  /** Opens above the button (default) or below it, when the tip would leave the top of a panel. */
  placement?: 'top' | 'bottom';
  /** `center` (default) over the button, or `start`: from the button's left edge, for a narrow column. */
  align?: 'center' | 'start';
  className?: string;
  /**
   * A visible mark instead of the (i): a glyph and a few words (`Alert`), in the warning colour.
   * The button's name is then `buttonLabel`, which must start with those words.
   */
  badge?: { icon: LucideIcon; text: string; compact?: boolean };
  buttonLabel?: string;
  /**
   * The tip is placed against the screen, not its parent, so a table or a list that clips what
   * overflows (or scrolls) cannot cut it off. A scroll or a resize closes it.
   */
  fixed?: boolean;
}

/** How long the tip stays after the pointer leaves, so it can cross to the tip (WCAG 1.4.13). */
export const TIP_CLOSE_DELAY_MS = 200;

/**
 * The (i) after a label. A real button, so it is reached by Tab. The tip opens while the button
 * or the tip itself is hovered, while the button has the focus, and after a click or tap (which
 * toggles it: Safari does not focus a button on a click). It closes on Escape, on a second click,
 * on a press elsewhere, and a moment after the pointer and the focus have left. The tip is the
 * button's description (`aria-describedby`); it is in the page while closed (not displayed), so
 * the description is always there and a closed tip takes no room.
 */
export function InfoTip({
  about,
  children,
  placement = 'top',
  align = 'center',
  className,
  badge,
  buttonLabel,
  fixed = false,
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
  const button = useRef<HTMLButtonElement>(null);
  const tip = useRef<HTMLSpanElement>(null);
  const [spot, setSpot] = useState<{ style: CSSProperties; above: boolean } | undefined>(undefined);
  // Closed, the place is let go: the next opening is measured afresh, not drawn first where it was.
  if (!open && spot !== undefined) setSpot(undefined);

  // Fixed: below the button (above it where there is no room), inside the screen.
  useLayoutEffect(() => {
    if (!fixed || !open || !button.current || !tip.current) return;
    const anchor = button.current.getBoundingClientRect();
    const box = tip.current.getBoundingClientRect();
    const margin = 8;
    const left = Math.max(margin, Math.min(anchor.left, window.innerWidth - box.width - margin));
    const below = anchor.bottom + margin;
    const above = below + box.height > window.innerHeight - margin;
    const top = above ? Math.max(margin, anchor.top - margin - box.height) : below;
    setSpot({
      style: { position: 'fixed', top, left, bottom: 'auto', transform: 'none' },
      above,
    });
  }, [fixed, open]);

  useEffect(() => {
    if (!fixed || !open) return;
    const close = () => {
      setPinned(false);
      setHovered(false);
      setFocused(false);
      setDismissed(true);
    };
    window.addEventListener('scroll', close, true);
    window.addEventListener('resize', close);
    return () => {
      window.removeEventListener('scroll', close, true);
      window.removeEventListener('resize', close);
    };
  }, [fixed, open]);

  useEffect(
    () => () => {
      clearTimeout(leaveTimer.current);
    },
    [],
  );

  // A press elsewhere lets go of a tip opened by a click.
  useEffect(() => {
    if (!pinned) return;
    function onPointerDown(event: PointerEvent) {
      if (!wrap.current?.contains(event.target as Node)) setPinned(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
    };
  }, [pinned]);

  return (
    // Pointer events only open and close the tip; the button inside is the control.
    <span
      ref={wrap}
      className={cx(styles.wrap, align === 'start' && styles.wrapStart, className)}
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
        ref={button}
        type="button"
        className={cx(styles.button, badge && styles.badge, badge?.compact && styles.badgeCompact)}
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
        <Icon icon={badge?.icon ?? Info} size="sm" />
        {badge && !badge.compact && <span>{badge.text}</span>}
      </button>
      <span
        ref={tip}
        style={fixed && open ? spot?.style : undefined}
        // Flipped above the button: the hover bridge is on the tip's lower side.
        data-above={fixed && open && spot?.above ? '' : undefined}
        id={tipId}
        role="tooltip"
        className={cx(
          styles.tip,
          placement === 'bottom' && styles.bottom,
          align === 'start' && styles.start,
        )}
        data-open={open ? '' : undefined}
      >
        {children}
      </span>
    </span>
  );
}
