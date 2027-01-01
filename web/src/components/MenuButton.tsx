import { Check, ChevronDown, Ellipsis, type LucideIcon } from 'lucide-react';
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { flushSync } from 'react-dom';
import { COARSE_POINTER_QUERY, PHONE_QUERY } from '../breakpoints';
import { BottomSheet } from './BottomSheet';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import { ListMenu, type ListMenuOption } from './ListMenu';
import { useMediaQuery } from './useMediaQuery';
import styles from './MenuButton.module.css';

/** About one row of the list menu and its insets: enough to tell whether it fits below. */
const ROW_PX = 48;
/** The gap the menu keeps from the window's edge (`--space-2`). */
const EDGE_PX = 8;

export interface MenuButtonProps {
  /** The button's accessible name and tooltip. */
  label: string;
  /** Names the menu for assistive technology. */
  menuLabel: string;
  /** The commands, in order; none is checked (or the values, with `value`). */
  options: readonly ListMenuOption[];
  /** A command was picked: the menu is already closed. */
  onChoose: (value: string) => void;
  /** The button's icon: "⋯" by default. */
  icon?: LucideIcon;
  /** Which edge of the button the menu lines up with. */
  align?: 'start' | 'end';
  /**
   * A row's own action in a narrow list (a feed row's "⋯"): a quiet icon drawn at `--size-chip`,
   * so the row's words keep the room. On touch its target is still a finger's, grown toward the
   * row, never past its end.
   */
  rowAction?: boolean;
  /**
   * The button is a text link of `label`'s words, no icon (a form's "Add condition"): a menu of
   * what can be added, where an icon alone would not say it.
   */
  text?: boolean;
  /**
   * A menu of values, not commands: the option with this value is checked (`ListMenu`'s radio
   * items), and opened from the keyboard the focus starts on it.
   */
  value?: string;
  /**
   * The button shows `icon`, these words and a chevron, filled as a segmented track beside it and
   * never outlined: the value in force ("Dune") or what the menu holds ("Filters"). The words
   * keep one line and end in an ellipsis where the button is short of room; they are its tooltip.
   * `label` stays its accessible name and holds the words (the feed's saved filters, 2026-11-26).
   */
  words?: string;
  /** With `words`: a value of the menu is in force, and the button is tinted with the accent. */
  chosen?: boolean;
  /**
   * An icon among the top bar's own (the theme): borderless and round, in the secondary text
   * colour, the chip fill under the pointer, as the bar's other icon buttons are drawn.
   */
  quiet?: boolean;
  /**
   * On a phone (under 600 px) or a touch screen (a coarse pointer), the commands open in a
   * `BottomSheet` named `menuLabel`, one finger-high row each, as the app's other phone menus do,
   * never a list that could open over what it is about (a face tile's "⋯", 2026-12-02). A desktop
   * keeps the list hanging from the button.
   */
  sheet?: boolean;
  className?: string;
}

/** The nearest box that scrolls up and down, whose edges the menu must stay inside. */
function scrollerOf(element: HTMLElement): HTMLElement | null {
  for (let at = element.parentElement; at !== null; at = at.parentElement) {
    const { overflowY } = getComputedStyle(at);
    if (overflowY === 'auto' || overflowY === 'scroll') return at;
  }
  return null;
}

/**
 * An icon button ("⋯") that opens a short menu of commands (`ListMenu`, plain): a click opens it
 * and shuts it, a pick or a press outside closes it, Escape and Tab close it and give the focus
 * back. It hangs below the button, or above it where the list would not fit below. With `value`
 * and `words` it is a menu of values that names the one in force (the phone feed's saved filters).
 */
export function MenuButton({
  label,
  menuLabel,
  options,
  onChoose,
  icon = Ellipsis,
  align = 'end',
  rowAction = false,
  text = false,
  value,
  words,
  chosen = false,
  quiet = false,
  sheet = false,
  className,
}: MenuButtonProps) {
  const root = useRef<HTMLSpanElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const phone = useMediaQuery(PHONE_QUERY);
  const touch = useMediaQuery(COARSE_POINTER_QUERY);
  const inSheet = sheet && (phone || touch);
  const [open, setOpen] = useState<'pointer' | 'keyboard' | null>(null);
  const [side, setSide] = useState<'above' | 'below'>('below');
  const [room, setRoom] = useState<number | null>(null);

  const close = useCallback((byKeyboard: boolean) => {
    setOpen(null);
    if (byKeyboard) button.current?.focus();
  }, []);

  // Below when the list fits there, in the box that scrolls or the window; else above.
  useLayoutEffect(() => {
    const element = button.current;
    if (open === null || element === null) return;
    const box = element.getBoundingClientRect();
    const scroller = scrollerOf(element);
    const bottom = scroller === null ? window.innerHeight : scroller.getBoundingClientRect().bottom;
    const top = scroller === null ? 0 : scroller.getBoundingClientRect().top;
    const need = options.length * ROW_PX;
    setSide(bottom - box.bottom >= need || box.top - top < need ? 'below' : 'above');
    // The room on the side it opens toward, so a long value's row truncates on screen rather than
    // running past the window's edge (a side panel's button near the left, 2026-11-27).
    setRoom(
      Math.floor(align === 'end' ? box.right - EDGE_PX : window.innerWidth - box.left - EDGE_PX),
    );
  }, [open, options.length, align]);

  // A press outside the button and its menu closes it (a sheet closes itself, on its scrim).
  useEffect(() => {
    if (open === null || inSheet) return;
    const onDown = (event: PointerEvent) => {
      const element = root.current;
      if (element !== null && event.target instanceof Node && !element.contains(event.target)) {
        close(false);
      }
    };
    document.addEventListener('pointerdown', onDown);
    return () => {
      document.removeEventListener('pointerdown', onDown);
    };
  }, [open, close, inSheet]);

  return (
    <span
      ref={root}
      className={cx(
        styles.menuButtonRoot,
        words !== undefined && styles.menuButtonRootWords,
        className,
      )}
    >
      <Button
        ref={button}
        icon={!text && words === undefined}
        variant={text ? 'link' : rowAction || quiet ? 'text' : 'secondary'}
        className={cx(
          rowAction && !text && styles.menuButtonRowAction,
          quiet && styles.menuButtonQuiet,
          words !== undefined && styles.menuButtonValue,
        )}
        aria-label={text ? undefined : label}
        title={text ? undefined : (words ?? label)}
        data-chosen={words !== undefined && chosen ? '' : undefined}
        aria-haspopup="menu"
        aria-expanded={open !== null}
        onClick={(event) => {
          // A click from the keyboard (Enter, Space) has no pointer: the menu takes the focus.
          setOpen((was) => (was !== null ? null : event.detail === 0 ? 'keyboard' : 'pointer'));
        }}
      >
        {text ? (
          label
        ) : words !== undefined ? (
          <>
            <Icon icon={icon} size="sm" />
            <span className={styles.menuButtonWords}>{words}</span>
            <Icon icon={ChevronDown} size="sm" />
          </>
        ) : (
          <Icon icon={icon} size={rowAction ? 'sm' : 'md'} />
        )}
      </Button>
      {open !== null && inSheet && (
        <BottomSheet
          title={menuLabel}
          onClose={() => {
            close(true);
          }}
        >
          <ul className={styles.menuSheetList} role="menu" aria-label={menuLabel}>
            {options.map((option, index) => [
              // A new group starts, as in the popover (ListMenu's divider).
              option.divider === true && index > 0 && (
                <li
                  key={`${option.value}-divider`}
                  role="separator"
                  aria-label={option.groupLabel ?? undefined}
                  className={styles.menuSheetDivider}
                />
              ),
              option.divider === true && option.groupLabel != null && (
                <li
                  key={`${option.value}-group`}
                  aria-hidden="true"
                  className={styles.menuSheetGroup}
                >
                  {option.groupLabel}
                </li>
              ),
              <li key={option.value} role="none">
                <button
                  type="button"
                  {...(value === undefined || option.command === true
                    ? { role: 'menuitem' }
                    : { role: 'menuitemradio', 'aria-checked': option.value === value })}
                  className={styles.menuSheetRow}
                  aria-disabled={option.disabled === true ? true : undefined}
                  onClick={() => {
                    if (option.disabled === true) return;
                    // The sheet goes first and gives the focus back, then the command runs.
                    flushSync(() => {
                      close(true);
                    });
                    onChoose(option.value);
                  }}
                >
                  {option.lead !== undefined && (
                    <span className={styles.menuSheetLead} aria-hidden="true">
                      {option.lead}
                    </span>
                  )}
                  <span>{option.label}</span>
                  {value !== undefined && option.command !== true && option.value === value && (
                    <span className={styles.menuSheetCheck}>
                      <Icon icon={Check} size="sm" />
                    </span>
                  )}
                </button>
              </li>,
            ])}
          </ul>
        </BottomSheet>
      )}
      {open !== null && !inSheet && (
        <ListMenu
          label={menuLabel}
          options={options}
          value={value ?? ''}
          plain={value === undefined}
          side={side}
          align={align}
          takeFocus={open === 'keyboard'}
          className={styles.menuButtonList}
          {...(room === null ? {} : { maxWidth: room })}
          onChoose={(value) => {
            close(open === 'keyboard');
            onChoose(value);
          }}
          onClose={close}
        />
      )}
    </span>
  );
}
