import { Check } from 'lucide-react';
import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './ListMenu.module.css';

export interface ListMenuOption {
  value: string;
  label: string;
  /** A short muted word before the label (a preset's slot), in tabular figures; not part of the name read out. */
  lead?: string;
  /** Shown but not choosable (a reason, or a command that is off for now): aria-disabled, dimmed, a pick does nothing. */
  disabled?: boolean;
  /** A hairline above the option: a new group starts (the one grouping of filters, 2026-11-08). */
  divider?: boolean;
  /** With `divider`: the new group's name, small and muted under the hairline; a name, never a row to pick. */
  groupLabel?: string | null;
  /** A command among values (a menu of values' last row, "Edit conditions"): a plain item, never checked. */
  command?: boolean;
}

export interface ListMenuProps {
  /** Names the menu for assistive technology. */
  label: string;
  options: readonly ListMenuOption[];
  /** The option that is checked. */
  value: string;
  /** An option was picked (Enter, Space or a click). The menu is closed by the owner. */
  onChoose: (value: string) => void;
  /** Escape, Tab or a click outside: the owner closes the menu. The flag says it was the keyboard. */
  onClose: (byKeyboard: boolean) => void;
  /** Where the menu stands against the control it is opened from. */
  side?: 'above' | 'below';
  align?: 'start' | 'end';
  /** Takes the focus into the menu, as a menu opened from the keyboard does. */
  takeFocus?: boolean;
  /** Opened by the pointer resting on its control: it holds no focus and the keys of the view still work. */
  hover?: boolean;
  className?: string;
  /** The room on the side it opens toward, in px: the menu never runs past the window's edge. */
  maxWidth?: number;
  /** A list of commands: plain menu items, none of them checked (the first is the one the keys start on). */
  plain?: boolean;
}

/**
 * A short list of choices that opens beside a control, in the surface of the Select's open
 * list (WAI-ARIA menu with radio items): arrows, Home and End move, Enter and Space pick,
 * Escape closes and gives the focus back. The checked item is the control's current value.
 * Opened from the pointer it keeps the focus where it was and the pointer works it.
 */
export function ListMenu({
  label,
  options,
  value,
  onChoose,
  onClose,
  side = 'above',
  align = 'start',
  takeFocus = false,
  hover = false,
  className,
  maxWidth,
  plain = false,
}: ListMenuProps) {
  const id = useId();
  // A value none of the options has (the phone's speed menu at 0.5×) checks none of them.
  const checked = plain ? -1 : options.findIndex((option) => option.value === value);
  /**
   * The row the keys are on, by its value: rows read again while the menu is open (a filter saved
   * elsewhere) keep it on the same row, so Enter never picks another. Its row gone, the keys stay
   * on the row in its place.
   */
  const [activeRow, setActiveRow] = useState(() => {
    const at = Math.max(checked, 0);
    return { value: options[at]?.value ?? null, at };
  });
  const byValue = options.findIndex((option) => option.value === activeRow.value);
  const active = byValue >= 0 ? byValue : Math.max(0, Math.min(activeRow.at, options.length - 1));
  const setActive = (at: number) => {
    setActiveRow({ value: options[at]?.value ?? null, at });
  };
  const items = useRef<(HTMLLIElement | null)[]>([]);

  useEffect(() => {
    if (takeFocus) items.current[Math.max(checked, 0)]?.focus();
    // Only when the menu opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  /** The rows by their values: the effect below runs when the rows change, not on every new array of the same rows. */
  const rowsKey = options.map((option) => option.value).join('\u0001');

  // A list that is read while the menu is open (the presets) replaces the rows: the keys' focus is put back.
  useEffect(() => {
    if (!takeFocus) return;
    if (items.current[active] !== document.activeElement) items.current[active]?.focus();
    // Only when the rows change.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [rowsKey]);

  const move = (to: number) => {
    const at = Math.min(options.length - 1, Math.max(0, to));
    setActive(at);
    items.current[at]?.focus();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLUListElement>) => {
    const choose = () => {
      const option = options[active];
      if (option && option.disabled !== true) onChoose(option.value);
    };
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        move(active + 1);
        break;
      case 'ArrowUp':
        event.preventDefault();
        move(active - 1);
        break;
      case 'Home':
        event.preventDefault();
        move(0);
        break;
      case 'End':
        event.preventDefault();
        move(options.length - 1);
        break;
      case 'Enter':
      case ' ':
        event.preventDefault();
        choose();
        break;
      case 'Escape':
        // The Escape that closes the menu goes no further (not out of the view around it).
        event.preventDefault();
        event.stopPropagation();
        onClose(true);
        break;
      case 'Tab':
        onClose(true);
        break;
      default:
    }
  };

  return (
    <ul
      role="menu"
      data-overlay=""
      aria-label={label}
      data-stage-menu=""
      data-hover={hover ? '' : undefined}
      data-side={side}
      data-align={align}
      className={cx(styles.menu, className)}
      style={maxWidth === undefined ? undefined : { maxWidth: `min(20rem, ${String(maxWidth)}px)` }}
      onKeyDown={onKeyDown}
      onMouseDown={(event) => {
        // Keep the focus where it is while the pointer works the list.
        event.preventDefault();
      }}
    >
      {options.map((option, index) => [
        option.divider === true && index > 0 && (
          <li
            key={`${option.value}-divider`}
            role="separator"
            aria-label={option.groupLabel ?? undefined}
            className={styles.divider}
          />
        ),
        option.divider === true && option.groupLabel != null && (
          <li key={`${option.value}-group`} aria-hidden="true" className={styles.groupLabel}>
            {option.groupLabel}
          </li>
        ),
        // eslint-disable-next-line jsx-a11y/click-events-have-key-events, jsx-a11y/no-noninteractive-element-interactions -- the menu's keys pick
        <li
          key={option.value}
          id={`${id}-${String(index)}`}
          ref={(element) => {
            items.current[index] = element;
          }}
          role={plain || option.command === true ? 'menuitem' : 'menuitemradio'}
          aria-checked={plain || option.command === true ? undefined : index === checked}
          tabIndex={index === active ? 0 : -1}
          data-active={index === active ? '' : undefined}
          className={styles.option}
          title={plain ? option.label : undefined}
          aria-disabled={option.disabled === true ? true : undefined}
          data-disabled={option.disabled === true ? '' : undefined}
          onMouseMove={() => {
            if (index !== active) setActive(index);
          }}
          onClick={() => {
            if (option.disabled !== true) onChoose(option.value);
          }}
        >
          {option.lead !== undefined && (
            <span className={styles.optionLead} aria-hidden="true">
              {option.lead}
            </span>
          )}
          <span className={styles.optionText}>{option.label}</span>
          {index === checked && <Icon icon={Check} size="sm" />}
        </li>,
      ])}
    </ul>
  );
}
