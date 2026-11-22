import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  type KeyboardEvent,
  type MouseEvent,
  type PointerEvent,
  type ReactNode,
} from 'react';
import { ListMenu, type ListMenuOption } from '../components/ListMenu';
import { useWheelNotches } from '../components/useWheelNotches';
import styles from './screens.module.css';
import { useDismiss } from './useDismiss';

/** The pointer rests on the button this long before the menu opens. */
export const HOVER_OPEN_MS = 400;
/** A finger held on the button this long opens it. */
export const LONG_PRESS_MS = 500;
/** A finger that moves farther than this while held is dragging, not pressing. */
const LONG_PRESS_SLOP_PX = 10;
/** The pointer has left the button and its menu this long before a menu it opened closes. */
const HOVER_CLOSE_MS = 200;

type OpenedBy = 'hover' | 'keyboard' | 'touch';

export interface StageMenuButtonProps {
  /** The accessible name of the button. */
  label: string;
  /** The tooltip. */
  title: string;
  children: ReactNode;
  menuLabel: string;
  options: readonly ListMenuOption[];
  /** The checked option. */
  value: string;
  /** An option was picked: the menu is closed. */
  onChoose: (value: string) => void;
  /** What a click does. It acts and never opens the menu, which opens by hover, long press or Up. */
  onPress?: () => void;
  /**
   * A click (a tap) opens the menu, or shuts it, instead of acting: for a button that is only its
   * menu, as the speed on a phone held upright.
   */
  pressOpens?: boolean;
  /** The button's own look (default: the control bar's square button). */
  className?: string;
  /** A finger held on the button opens the menu (default). Off: a finger only taps. */
  longPress?: boolean;
  /** The button toggles something: its state, as aria-pressed. */
  toggled?: boolean;
  /** Enter opens the menu, as Up does, instead of pressing; Space still presses. */
  enterOpens?: boolean;
  /** The menu opened, by whatever means: the owner can read what it will list. */
  onOpen?: () => void;
  /** A list of plain commands, none of them checked. */
  plain?: boolean;
  /** The button shows an icon, not text: it keeps the square box and centring of the bar's other icon buttons. */
  icon?: boolean;
  /** A class for the open menu (the presets menu has the menu sizing of named items). */
  menuClassName?: string;
  /** The menu hangs from the side of its button that has room: its right edge when the button is in the right half of the screen. */
  alignToRoom?: boolean;
  /** Nothing to act on (a clip this browser cannot play): the button is disabled and opens nothing. */
  disabled?: boolean;
  /**
   * The mouse wheel over the button or its menu: +1 a notch up (the next
   * value, a larger step), -1 a notch down. The page does not scroll under it (`useWheelNotches`).
   */
  onWheelStep?: (direction: 1 | -1) => void;
}

/**
 * A control-bar button with a menu that opens above it: by resting the
 * pointer on it, by a long press of a finger, or by Up (or Alt+Down) on the keyboard. A
 * pick from the menu closes it. The menu is never opened by a click that acts.
 */
export function StageMenuButton({
  label,
  title,
  children,
  menuLabel,
  options,
  value,
  onChoose,
  onPress,
  pressOpens = false,
  className = styles.stageButton,
  longPress = true,
  toggled,
  enterOpens = false,
  onOpen,
  plain = false,
  icon = false,
  menuClassName,
  alignToRoom = false,
  disabled = false,
  onWheelStep,
}: StageMenuButtonProps) {
  const root = useRef<HTMLSpanElement>(null);
  useWheelNotches(root, disabled ? undefined : onWheelStep);
  const button = useRef<HTMLButtonElement>(null);
  const [openedBy, setOpenedBy] = useState<OpenedBy | null>(null);
  const open = openedBy !== null;

  const hover = useRef<ReturnType<typeof setTimeout> | null>(null);
  const leave = useRef<ReturnType<typeof setTimeout> | null>(null);
  const hold = useRef<ReturnType<typeof setTimeout> | null>(null);
  /** The finger is down, or a long press just opened the menu: its click is not a press. */
  const touching = useRef<'down' | 'opened' | null>(null);
  /** The pointer pressed the button: it does not open a menu again until it has left. */
  const pressed = useRef(false);
  /** Where the finger went down. */
  const origin = useRef<{ x: number; y: number } | null>(null);

  const clear = (timer: { current: ReturnType<typeof setTimeout> | null }) => {
    if (timer.current !== null) clearTimeout(timer.current);
    timer.current = null;
  };

  const close = useCallback((byKeyboard: boolean) => {
    setOpenedBy(null);
    if (byKeyboard) button.current?.focus();
  }, []);
  useDismiss(open, root, close);
  const opened = useRef(onOpen);
  useEffect(() => {
    opened.current = onOpen;
  });
  useEffect(() => {
    if (open) opened.current?.();
  }, [open]);

  // Above the button if the list fits there; else below; else on the side with more room, and
  // the list scrolls inside what is left. No row is ever off the screen. Placed again when the
  // window or the visual viewport (the keyboard, a pinch) changes while the menu is open; the
  // side it has stays while it still fits.
  useLayoutEffect(() => {
    if (!open) return;
    const place = () => {
      const menu = root.current?.querySelector<HTMLElement>('[data-stage-menu]');
      const anchor = button.current;
      if (!menu || !anchor) return;
      // The menu's offset from its button is the token --space-1; the margin to the edge is twice it.
      const offset = parseFloat(getComputedStyle(menu).getPropertyValue('--space-1')) || 4;
      const margin = 2 * offset;
      const view = window.visualViewport;
      const top = view?.offsetTop ?? 0;
      const left = view?.offsetLeft ?? 0;
      const height = view?.height ?? window.innerHeight;
      const width = view?.width ?? window.innerWidth;
      const rect = anchor.getBoundingClientRect();
      const above = rect.top - top - offset - margin;
      const below = top + height - rect.bottom - offset - margin;
      menu.style.maxHeight = '';
      menu.style.overflowY = '';
      menu.style.translate = '';
      const need = menu.offsetHeight;
      // No layout (a test DOM): nothing to measure.
      if (need === 0) return;
      const had: 'above' | 'below' = menu.dataset.side === 'below' ? 'below' : 'above';
      const other: 'above' | 'below' = had === 'above' ? 'below' : 'above';
      const room = (side: 'above' | 'below') => (side === 'above' ? above : below);
      let side = had;
      if (need > room(had) && (need <= room(other) || room(other) > room(had))) side = other;
      menu.dataset.side = side;
      if (alignToRoom) {
        menu.dataset.align = rect.left + rect.width / 2 > left + width / 2 ? 'end' : 'start';
      }
      if (need > room(side)) {
        menu.style.maxHeight = `${String(Math.max(room(side), 0))}px`;
        menu.style.overflowY = 'auto';
      }
      // Into the viewport sideways too.
      const box = menu.getBoundingClientRect();
      let shift = Math.min(0, left + width - margin - box.right);
      if (box.left + shift < left + margin) shift = left + margin - box.left;
      if (shift !== 0) menu.style.translate = `${String(shift)}px 0`;
    };
    place();
    window.addEventListener('resize', place);
    window.visualViewport?.addEventListener('resize', place);
    window.visualViewport?.addEventListener('scroll', place);
    return () => {
      window.removeEventListener('resize', place);
      window.visualViewport?.removeEventListener('resize', place);
      window.visualViewport?.removeEventListener('scroll', place);
    };
    // The list may change length while it is open (it is read on opening): placed again then.
  }, [open, options.length, alignToRoom]);

  useEffect(
    () => () => {
      clear(hover);
      clear(leave);
      clear(hold);
    },
    [],
  );

  const choose = (next: string) => {
    const byKeyboard = openedBy === 'keyboard';
    close(byKeyboard);
    onChoose(next);
  };

  const onPointerEnter = (event: PointerEvent) => {
    clear(leave);
    // A button that opens on a press opens on nothing else: a pointer resting on it opens nothing.
    if (event.pointerType === 'touch' || open || pressed.current || pressOpens || disabled) return;
    clear(hover);
    hover.current = setTimeout(() => {
      hover.current = null;
      setOpenedBy('hover');
    }, HOVER_OPEN_MS);
  };
  const onPointerLeave = (event: PointerEvent) => {
    if (event.pointerType === 'touch') return;
    clear(hover);
    pressed.current = false;
    if (openedBy === 'hover') {
      clear(leave);
      leave.current = setTimeout(() => {
        leave.current = null;
        setOpenedBy(null);
      }, HOVER_CLOSE_MS);
    }
  };

  const onPointerDown = (event: PointerEvent) => {
    clear(hover);
    if (event.pointerType === 'touch') {
      if (!longPress) return;
      touching.current = 'down';
      origin.current = { x: event.clientX, y: event.clientY };
      clear(hold);
      hold.current = setTimeout(() => {
        hold.current = null;
        touching.current = 'opened';
        setOpenedBy('touch');
      }, LONG_PRESS_MS);
    } else {
      touching.current = null;
      pressed.current = true;
    }
  };
  /** The finger slid away: a drag, not a press. */
  const onPointerMove = (event: PointerEvent) => {
    const start = origin.current;
    if (touching.current !== 'down' || start === null) return;
    if (Math.hypot(event.clientX - start.x, event.clientY - start.y) > LONG_PRESS_SLOP_PX) {
      clear(hold);
      touching.current = null;
    }
  };
  const endTouch = (event: PointerEvent) => {
    clear(hold);
    origin.current = null;
    if (touching.current === 'down' || event.type === 'pointercancel') touching.current = null;
    else if (touching.current === 'opened') {
      // The click of the lifted finger comes at once and consumes it; if none comes, it ends here.
      setTimeout(() => {
        touching.current = null;
      }, 0);
    }
  };

  const onClick = (event: MouseEvent) => {
    // The click that ends a long press opened the menu; it presses nothing.
    if (touching.current === 'opened') {
      touching.current = null;
      event.preventDefault();
      return;
    }
    clear(hover);
    if (pressOpens) {
      // A key (Enter, Space) gives the menu the focus; a finger or the mouse leaves it on the button.
      // A menu the pointer opened on its way (hover, before this option) is kept, not shut.
      if (openedBy === 'hover') setOpenedBy('touch');
      else setOpenedBy(open ? null : event.detail === 0 ? 'keyboard' : 'touch');
      return;
    }
    setOpenedBy(null);
    onPress?.();
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (enterOpens && event.key === 'Enter' && !open) {
      event.preventDefault();
      setOpenedBy('keyboard');
      return;
    }
    if ((event.key === 'ArrowUp' || (event.key === 'ArrowDown' && event.altKey)) && !open) {
      event.preventDefault();
      setOpenedBy('keyboard');
    }
  };

  return (
    <span
      ref={root}
      className={styles.menuGroup}
      onPointerEnter={onPointerEnter}
      onPointerLeave={onPointerLeave}
    >
      <button
        ref={button}
        type="button"
        className={className}
        disabled={disabled}
        data-text={icon ? undefined : ''}
        aria-label={label}
        title={title}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-pressed={toggled}
        onClick={onClick}
        onKeyDown={onKeyDown}
        onPointerDown={onPointerDown}
        onPointerMove={onPointerMove}
        onPointerUp={endTouch}
        onPointerCancel={endTouch}
        onContextMenu={(event) => {
          // A long press of a finger asks the browser for its own menu too.
          if (touching.current !== null) event.preventDefault();
        }}
      >
        <span aria-hidden="true" className={icon ? styles.stageIcon : undefined}>
          {children}
        </span>
      </button>
      {open && (
        <ListMenu
          label={menuLabel}
          options={options}
          value={value}
          takeFocus={openedBy === 'keyboard'}
          hover={openedBy === 'hover'}
          plain={plain}
          className={menuClassName}
          onChoose={choose}
          onClose={close}
        />
      )}
    </span>
  );
}
