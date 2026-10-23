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
import styles from './screens.module.css';
import { useDismiss } from './useDismiss';

/** The pointer rests on the button this long before the menu opens. */
export const HOVER_OPEN_MS = 400;
/** A finger held on the button this long opens it. */
export const LONG_PRESS_MS = 500;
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
  onPress: () => void;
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
}: StageMenuButtonProps) {
  const root = useRef<HTMLSpanElement>(null);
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

  const clear = (timer: { current: ReturnType<typeof setTimeout> | null }) => {
    if (timer.current !== null) clearTimeout(timer.current);
    timer.current = null;
  };

  const close = useCallback((byKeyboard: boolean) => {
    setOpenedBy(null);
    if (byKeyboard) button.current?.focus();
  }, []);
  useDismiss(open, root, close);

  // Above the button if the list fits there; else below; else on the side with more room, and
  // the list scrolls inside what is left. No row is ever off the screen.
  useLayoutEffect(() => {
    if (!open) return;
    const menu = root.current?.querySelector<HTMLElement>('[data-stage-menu]');
    const anchor = button.current;
    if (!menu || !anchor) return;
    const gap = 8;
    const rect = anchor.getBoundingClientRect();
    const above = rect.top - gap;
    const below = window.innerHeight - rect.bottom - gap;
    menu.style.maxHeight = '';
    menu.style.overflowY = '';
    const need = menu.offsetHeight;
    // No layout (a test DOM): nothing to measure.
    if (need === 0) return;
    let side: 'above' | 'below' = 'above';
    if (need > above) side = need <= below || below > above ? 'below' : 'above';
    const room = side === 'above' ? above : below;
    menu.dataset.side = side;
    if (need > room) {
      menu.style.maxHeight = `${String(Math.max(room, 0))}px`;
      menu.style.overflowY = 'auto';
    }
  }, [open]);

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
    if (event.pointerType === 'touch' || open || pressed.current) return;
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
      touching.current = 'down';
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
  const endTouch = () => {
    clear(hold);
    if (touching.current === 'down') touching.current = null;
  };

  const onClick = (event: MouseEvent) => {
    // The click that ends a long press opened the menu; it presses nothing.
    if (touching.current === 'opened') {
      touching.current = null;
      event.preventDefault();
      return;
    }
    clear(hover);
    setOpenedBy(null);
    onPress();
  };

  const onKeyDown = (event: KeyboardEvent) => {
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
        className={styles.stageButton}
        data-text=""
        aria-label={label}
        title={title}
        aria-haspopup="menu"
        aria-expanded={open}
        onClick={onClick}
        onKeyDown={onKeyDown}
        onPointerDown={onPointerDown}
        onPointerUp={endTouch}
        onPointerCancel={endTouch}
        onContextMenu={(event) => {
          // A long press of a finger asks the browser for its own menu too.
          if (touching.current !== null) event.preventDefault();
        }}
      >
        <span aria-hidden="true">{children}</span>
      </button>
      {open && (
        <ListMenu
          label={menuLabel}
          options={options}
          value={value}
          takeFocus={openedBy === 'keyboard'}
          hover={openedBy === 'hover'}
          onChoose={choose}
          onClose={close}
        />
      )}
    </span>
  );
}
