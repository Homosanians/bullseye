import { ChevronUp } from 'lucide-react';
import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type KeyboardEvent,
  type MouseEvent,
  type PointerEvent,
  type ReactNode,
} from 'react';
import { Icon } from '../components/Icon';
import { ListMenu, type ListMenuOption } from '../components/ListMenu';
import styles from './screens.module.css';
import { useDismiss } from './useDismiss';

/** The pointer rests on the button this long before the menu opens. */
export const HOVER_OPEN_MS = 300;
/** A finger held on the button this long opens it. */
export const LONG_PRESS_MS = 500;
/** The pointer has left the button and its menu this long before a menu it opened closes. */
const HOVER_CLOSE_MS = 250;

type OpenedBy = 'hover' | 'keyboard' | 'click' | 'touch';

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
  /**
   * What a click does. Without it the click opens the menu (the speed button); with it the
   * button is a split: the click acts, and the menu opens by hover, long press, the small
   * chevron or Down.
   */
  onPress?: () => void;
  /** The name of the chevron. Given for a split button only. */
  chevronLabel?: string;
}

/**
 * A control-bar button with a menu that opens above it: by resting the
 * pointer on it, by a long press of a finger, by its chevron, or by Down on the keyboard. A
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
  chevronLabel,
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

  useEffect(
    () => () => {
      clear(hover);
      clear(leave);
      clear(hold);
    },
    [],
  );

  // Escape closes the menu wherever the focus is (a menu the pointer opened has none), and
  // goes no further: the view around it must not take it as "leave".
  useEffect(() => {
    if (!open) return;
    const onKey = (event: globalThis.KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      close(true);
    };
    document.addEventListener('keydown', onKey, true);
    return () => {
      document.removeEventListener('keydown', onKey, true);
    };
  }, [open, close]);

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
    if (onPress === undefined) {
      setOpenedBy(open ? null : event.detail === 0 ? 'keyboard' : 'click');
      return;
    }
    setOpenedBy(null);
    onPress();
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'ArrowDown' && !open) {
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
      {onPress && (
        <button
          type="button"
          tabIndex={-1}
          className={styles.menuChevron}
          aria-label={chevronLabel}
          title={chevronLabel}
          aria-expanded={open}
          onClick={(event) => {
            setOpenedBy(open ? null : event.detail === 0 ? 'keyboard' : 'click');
          }}
        >
          <Icon icon={ChevronUp} size="xs" />
        </button>
      )}
      {open && (
        <ListMenu
          label={menuLabel}
          options={options}
          value={value}
          takeFocus={openedBy === 'keyboard'}
          onChoose={choose}
          onClose={close}
        />
      )}
    </span>
  );
}
