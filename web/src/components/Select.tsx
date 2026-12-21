import { Check, ChevronDown, type LucideIcon } from 'lucide-react';
import {
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type ButtonHTMLAttributes,
  type CSSProperties,
  type KeyboardEvent,
  type ReactNode,
  type Ref,
} from 'react';
import { cx } from './cx';
import { SAVE_FAILED_CLASS, saveFailureProps, type SaveFailure } from './saveFailure';
import { Icon } from './Icon';
import styles from './Select.module.css';
import fieldStyles from './TextInput.module.css';

export interface SelectOption {
  value: string;
  label: string;
  /** Shown greyed and skipped by the keys. */
  disabled?: boolean;
  /**
   * The group it is listed in (one grouping for the filter pickers, 2026-11-08): options of one
   * group stand together, a hairline between groups. The keys walk through them as one list.
   */
  group?: string;
  /** The group's small muted label over its first option; none (System, "Off") draws only the line. */
  groupLabel?: string | null;
}

/** What `onChange` receives: the part of a change event that call sites read. */
/** The looks of the Select family (`Select`, `SelectField`): one trigger, three surfaces. */
export type SelectVariant = 'outline' | 'filled' | 'quiet';

export interface SelectChangeEvent {
  target: { value: string; name: string };
  currentTarget: { value: string; name: string };
}

export interface SelectProps {
  label: string;
  hideLabel?: boolean;
  options: readonly SelectOption[];
  /**
   * White with a border (default), filled grey, or `quiet`: no edge and no fill, as wide as its
   * words, the chevron after them (a property of the thing on its title line: a filter's
   * "Everyone" beside its name; a row's own small choice at its end). Never a form field's look
   * in a row of settings.
   */
  variant?: SelectVariant;
  /** A 16 px icon before the value, such as a magnifier on a long list of choices. */
  leadingIcon?: LucideIcon;
  /** Marks the select as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the select: a row's note and error. */
  describedBy?: string;
  /**
   * Its own save failed (README rule 23): the error ring for --motion-save-failed, the reason as
   * its tooltip and description (`useSaveFailures`).
   */
  saveFailure?: SaveFailure | null;
  /** Muted words on the field while the value is none of the options (a choice made elsewhere, such as days picked in the time menu). */
  placeholder?: string;
  value?: string;
  defaultValue?: string;
  onChange?: (event: SelectChangeEvent) => void;
  disabled?: boolean;
  /** Carried, with the value, by a hidden input so that a form submit still works. */
  name?: string;
  form?: string;
  id?: string;
  className?: string;
  /**
   * Several may be chosen: each option has a checkbox, the list stays open while they are ticked,
   * and the field shows the ticked ones' labels. `values` and `onToggle` replace `value` and
   * `onChange`; a locked option (`disabled`) cannot be changed.
   */
  multiple?: boolean;
  values?: readonly string[];
  onToggle?: (value: string, on: boolean) => void;
  /**
   * Starts with the list open; a click elsewhere closes it.
   * @internal For the gallery only.
   */
  defaultOpen?: boolean;
}

interface Placement {
  left: number;
  minWidth: number;
  top?: number;
  bottom?: number;
  maxHeight: number;
}

/** Pixels kept between the list and the viewport edge, and between the list and the field. */
const MARGIN = 8;
const GAP = 4;
const TYPEAHEAD_MS = 500;

/**
 * A select-only combobox (WAI-ARIA authoring practices): the closed state is the design
 * system's field, the open list is a popover in the same surface tokens as the other
 * popovers. The list stays inside the select's own box in the DOM, so it works inside a
 * dialog that makes the rest of the page inert.
 */
export function Select({
  label,
  hideLabel = false,
  options,
  variant = 'outline',
  leadingIcon,
  invalid = false,
  describedBy,
  saveFailure = null,
  placeholder,
  value,
  defaultValue,
  onChange,
  disabled = false,
  name,
  form,
  id,
  className,
  defaultOpen = false,
  multiple = false,
  values = [],
  onToggle,
}: SelectProps) {
  const generatedId = useId();
  const triggerId = id ?? generatedId;
  const listId = `${generatedId}-list`;
  const labelId = `${generatedId}-label`;
  const optionId = (index: number) => `${generatedId}-option-${String(index)}`;

  const [inner, setInner] = useState(defaultValue ?? options[0]?.value ?? '');
  const current = value ?? inner;
  const selectedIndex = multiple
    ? options.findIndex((option) => values.includes(option.value))
    : options.findIndex((option) => option.value === current);
  const isSelected = (index: number) =>
    multiple ? values.includes(options[index]?.value ?? '') : index === selectedIndex;

  const [open, setOpen] = useState(defaultOpen);
  const [active, setActive] = useState(defaultOpen ? Math.max(selectedIndex, 0) : -1);
  const [placement, setPlacement] = useState<Placement | null>(null);

  const box = useRef<HTMLDivElement>(null);
  const trigger = useRef<HTMLButtonElement>(null);
  const list = useRef<HTMLUListElement>(null);
  const typed = useRef({ text: '', timer: 0 });

  const enabled = (index: number) => !options[index]?.disabled;
  const step = (from: number, direction: 1 | -1) => {
    for (let index = from + direction; index >= 0 && index < options.length; index += direction) {
      if (enabled(index)) return index;
    }
    return from;
  };
  const edge = (direction: 1 | -1) => (direction === 1 ? step(-1, 1) : step(options.length, -1));

  const openAt = (index: number) => {
    setActive(index);
    setOpen(true);
  };
  const openList = () => {
    openAt(selectedIndex >= 0 && enabled(selectedIndex) ? selectedIndex : edge(1));
  };

  const close = () => {
    setOpen(false);
    window.clearTimeout(typed.current.timer);
    typed.current.text = '';
  };

  const choose = (index: number) => {
    const option = options[index];
    if (multiple) {
      // A tick keeps the list open: several are chosen one after another.
      if (option && !option.disabled) onToggle?.(option.value, !values.includes(option.value));
      return;
    }
    close();
    trigger.current?.focus();
    if (!option || option.disabled || option.value === current) return;
    if (value === undefined) setInner(option.value);
    const field = { value: option.value, name: name ?? '' };
    onChange?.({ target: field, currentTarget: field });
  };

  const place = useCallback(() => {
    const anchor = box.current?.getBoundingClientRect();
    if (!anchor) return;
    const viewWidth = document.documentElement.clientWidth;
    const viewHeight = window.innerHeight;
    const below = viewHeight - anchor.bottom - GAP - MARGIN;
    const above = anchor.top - GAP - MARGIN;
    const wanted = list.current?.scrollHeight ?? 0;
    const flip = wanted > below && above > below;
    const width = Math.max(list.current?.offsetWidth ?? 0, anchor.width);
    const left = Math.max(MARGIN, Math.min(anchor.left, viewWidth - width - MARGIN));
    setPlacement({
      left,
      minWidth: Math.min(anchor.width, viewWidth - 2 * MARGIN),
      ...(flip ? { bottom: viewHeight - anchor.top + GAP } : { top: anchor.bottom + GAP }),
      maxHeight: Math.max(flip ? above : below, 0),
    });
  }, []);

  useLayoutEffect(() => {
    if (open) place();
  }, [open, place, options]);

  useEffect(() => {
    if (!open) return;
    const outside = (event: Event) => {
      if (!box.current?.contains(event.target as Node)) setOpen(false);
    };
    const scrolled = (event: Event) => {
      // The list scrolling inside itself moves nothing.
      if (list.current?.contains(event.target as Node)) return;
      const anchor = box.current?.getBoundingClientRect();
      if (anchor && (anchor.bottom < 0 || anchor.top > window.innerHeight)) {
        // The field has been scrolled out of sight: the list has nothing to hang from.
        setOpen(false);
        return;
      }
      place();
    };
    document.addEventListener('pointerdown', outside);
    window.addEventListener('resize', place);
    window.addEventListener('scroll', scrolled, true);
    return () => {
      document.removeEventListener('pointerdown', outside);
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', scrolled, true);
    };
  }, [open, place]);

  useEffect(() => {
    if (!open || active < 0) return;
    const option = document.getElementById(`${generatedId}-option-${String(active)}`);
    // jsdom has no scrollIntoView.
    // eslint-disable-next-line @typescript-eslint/no-unnecessary-condition
    option?.scrollIntoView?.({ block: 'nearest' });
  }, [open, active, generatedId]);

  useEffect(() => {
    const pending = typed.current;
    return () => {
      window.clearTimeout(pending.timer);
    };
  }, []);

  const typeahead = (key: string) => {
    const state = typed.current;
    window.clearTimeout(state.timer);
    state.text += key.toLowerCase();
    state.timer = window.setTimeout(() => {
      state.text = '';
    }, TYPEAHEAD_MS);
    // One letter typed again and again walks through the options that start with it.
    const repeated = state.text.split('').every((letter) => letter === state.text[0]);
    const search = repeated ? (state.text[0] ?? '') : state.text;
    const from = open ? active : selectedIndex;
    const order = options.map((_, index) => index);
    const rotated = [...order.slice(from + (repeated ? 1 : 0)), ...order.slice(0, from + 1)];
    const hit = rotated.find(
      (index) => enabled(index) && options[index]?.label.toLowerCase().startsWith(search),
    );
    if (hit === undefined) return;
    if (open) setActive(hit);
    else openAt(hit);
  };

  const printable = (event: KeyboardEvent) =>
    event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey;

  const onKeyDown = (event: KeyboardEvent<HTMLButtonElement>) => {
    const { key } = event;
    if (!open) {
      if (['Enter', ' ', 'ArrowDown', 'ArrowUp', 'Home', 'End'].includes(key)) {
        event.preventDefault();
        if (key === 'Home') openAt(edge(1));
        else if (key === 'End') openAt(edge(-1));
        else openList();
      } else if (printable(event)) {
        event.preventDefault();
        typeahead(key);
      }
      return;
    }
    switch (key) {
      case 'ArrowDown':
        event.preventDefault();
        if (event.altKey) close();
        else setActive(step(active, 1));
        break;
      case 'ArrowUp':
        event.preventDefault();
        if (event.altKey) {
          if (enabled(active)) choose(active);
          else close();
        } else setActive(step(active, -1));
        break;
      case 'Home':
        event.preventDefault();
        setActive(edge(1));
        break;
      case 'End':
        event.preventDefault();
        setActive(edge(-1));
        break;
      case 'Enter':
        event.preventDefault();
        choose(active);
        break;
      case ' ':
        event.preventDefault();
        if (typed.current.text) typeahead(' ');
        else choose(active);
        break;
      case 'Escape':
        // The Escape that closes the list goes no further (not to a dialog around it).
        event.preventDefault();
        event.stopPropagation();
        close();
        break;
      case 'Tab':
        if (!multiple && active >= 0 && enabled(active)) choose(active);
        else close();
        break;
      default:
        if (printable(event)) {
          event.preventDefault();
          typeahead(key);
        }
    }
  };

  const shown = multiple
    ? options
        .filter((option) => values.includes(option.value))
        .map((option) => option.label)
        .join(', ')
    : (options[selectedIndex]?.label ??
      (placeholder === undefined ? '' : <span className={styles.placeholder}>{placeholder}</span>));
  const listStyle: CSSProperties | undefined = placement
    ? {
        left: placement.left,
        top: placement.top,
        bottom: placement.bottom,
        minWidth: placement.minWidth,
        ['--select-room' as string]: `${String(placement.maxHeight)}px`,
      }
    : undefined;

  const renderOption = (option: SelectOption, index: number) => (
    // eslint-disable-next-line jsx-a11y/click-events-have-key-events -- the keys work the combobox that owns the list
    <li
      key={option.value}
      id={optionId(index)}
      role="option"
      aria-selected={isSelected(index)}
      aria-disabled={option.disabled ? true : undefined}
      data-active={index === active ? '' : undefined}
      className={styles.option}
      onMouseMove={() => {
        if (!option.disabled && index !== active) setActive(index);
      }}
      onClick={() => {
        if (!option.disabled) choose(index);
      }}
    >
      {multiple && (
        <span
          className={styles.tick}
          data-on={isSelected(index) ? '' : undefined}
          aria-hidden="true"
        />
      )}
      <span className={styles.optionText}>{option.label}</span>
      {!multiple && isSelected(index) && <Icon icon={Check} size="sm" />}
    </li>
  );
  // Options of one group stand together, a hairline between groups (`group`); none: one list.
  const runs = options.some((option) => option.group !== undefined)
    ? options.reduce<
        { group: string; label: string | null; items: { option: SelectOption; index: number }[] }[]
      >((list, option, index) => {
        const group = option.group ?? '';
        const last = list[list.length - 1];
        if (last?.group === group) last.items.push({ option, index });
        else list.push({ group, label: option.groupLabel ?? null, items: [{ option, index }] });
        return list;
      }, [])
    : null;
  return (
    <div className={cx(fieldStyles.field, className)}>
      <label id={labelId} htmlFor={triggerId} className={hideLabel ? 'sr-only' : fieldStyles.label}>
        {label}
      </label>
      <SelectField
        boxRef={box}
        ref={trigger}
        id={triggerId}
        value={current}
        role="combobox"
        variant={variant}
        leadingIcon={leadingIcon}
        invalid={invalid || saveFailure !== null}
        className={cx(saveFailure && SAVE_FAILED_CLASS)}
        aria-labelledby={labelId}
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={listId}
        aria-activedescendant={open && active >= 0 ? optionId(active) : undefined}
        aria-invalid={invalid || saveFailure !== null ? true : undefined}
        aria-describedby={describedBy}
        {...saveFailureProps(saveFailure)}
        disabled={disabled}
        onClick={() => {
          if (open) close();
          else openList();
        }}
        onKeyDown={onKeyDown}
        onBlur={() => {
          if (open) close();
        }}
        shown={shown}
      >
        {name !== undefined && (
          <input type="hidden" name={name} value={current} form={form} disabled={disabled} />
        )}
        {open && (
          <ul
            ref={list}
            id={listId}
            role="listbox"
            aria-labelledby={labelId}
            aria-multiselectable={multiple ? true : undefined}
            className={cx(styles.list, multiple && styles.multiple)}
            style={listStyle}
            onMouseDown={(event) => {
              // Keep the focus on the combobox while the pointer works the list.
              event.preventDefault();
            }}
          >
            {runs === null
              ? options.map((option, index) => renderOption(option, index))
              : runs.map((run, at) => (
                  <li key={`${run.group}-${String(at)}`} role="none" className={styles.group}>
                    {run.label !== null && (
                      <span className={styles.groupLabel} aria-hidden="true">
                        {run.label}
                      </span>
                    )}
                    <ul
                      role="group"
                      aria-label={run.label ?? undefined}
                      className={styles.groupOptions}
                    >
                      {run.items.map(({ option, index }) => renderOption(option, index))}
                    </ul>
                  </li>
                ))}
          </ul>
        )}
      </SelectField>
    </div>
  );
}

export interface SelectFieldProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  /** The value in words, on the field. */
  shown: ReactNode;
  /** The field's look, one family with `Select` (its `variant`). */
  variant?: SelectVariant;
  leadingIcon?: LucideIcon;
  /** The refused look (a setting's error): the field's danger edge. */
  invalid?: boolean;
  ref?: Ref<HTMLButtonElement>;
  boxRef?: Ref<HTMLDivElement>;
  /** Drawn inside the field's box after the chevron (the `Select`'s list). */
  children?: ReactNode;
}

/**
 * The closed field of a `Select`: the box, the value, the chevron. A `Select` is one; a control
 * whose value is chosen in a `Popover` (`AloneOrSomeCell`) is another, so a value always looks
 * like a field and opens like one, never like a link. Its value is one line,
 * cut short with an ellipsis, never spread over several: a screen gives it short words and the whole in a `title`.
 */
export function SelectField({
  shown,
  variant = 'outline',
  leadingIcon,
  invalid = false,
  ref,
  boxRef,
  className,
  children,
  ...button
}: SelectFieldProps) {
  return (
    <div
      ref={boxRef}
      className={cx(
        styles.select,
        variant === 'filled' && styles.filled,
        variant === 'quiet' && styles.quiet,
        leadingIcon && styles.withLeading,
        invalid && fieldStyles.invalid,
      )}
    >
      {leadingIcon && <Icon icon={leadingIcon} size="sm" className={styles.leading} />}
      <button ref={ref} type="button" className={cx(styles.trigger, className)} {...button}>
        <span className={styles.value} title={typeof shown === 'string' ? shown : undefined}>
          {shown}
        </span>
      </button>
      <Icon icon={ChevronDown} size="sm" className={styles.chevron} />
      {children}
    </div>
  );
}
