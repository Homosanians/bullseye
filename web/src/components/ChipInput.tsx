import { useId, useState, type KeyboardEvent } from 'react';
import { Chip } from './Chip';
import { cx } from './cx';
import styles from './ChipInput.module.css';

export interface ChipInputProps {
  label: string;
  hideLabel?: boolean;
  values: readonly string[];
  onChange: (values: string[]) => void;
  placeholder?: string;
  /** Extra descriptions (a row's note). */
  describedBy?: string;
  disabled?: boolean;
  /** Marks the field as refused (a setting row's error). */
  invalid?: boolean;
  /**
   * Why the field was refused, under it as TextInput says it: the field marked, the words its
   * description. Never a line drawn beside the field by the screen.
   */
  error?: string;
  className?: string;
}

/**
 * Chips in a field with a text input after them. Enter or a comma adds what was typed (trimmed,
 * once); Backspace in an empty input removes the last chip; each chip has its remove button.
 */
export function ChipInput({
  label,
  hideLabel = false,
  values,
  onChange,
  placeholder,
  describedBy,
  disabled = false,
  invalid = false,
  error,
  className,
}: ChipInputProps) {
  const inputId = useId();
  const errorId = `${inputId}-error`;
  const marked = invalid || Boolean(error);
  const described = [describedBy, error ? errorId : undefined].filter(Boolean).join(' ');
  const [text, setText] = useState('');

  function add() {
    const value = text.trim();
    setText('');
    if (value === '' || values.includes(value)) return;
    onChange([...values, value]);
  }

  function onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (event.key === 'Enter' || event.key === ',') {
      event.preventDefault();
      add();
    } else if (event.key === 'Backspace' && text === '' && values.length > 0) {
      onChange(values.slice(0, -1));
    }
  }

  return (
    <div className={cx(styles.wrap, className)}>
      <label htmlFor={inputId} className={hideLabel ? 'sr-only' : styles.label}>
        {label}
      </label>
      <div className={cx(styles.field, disabled && styles.disabled, marked && styles.invalid)}>
        {values.map((value) => (
          <Chip
            key={value}
            label={value}
            onRemove={
              disabled
                ? undefined
                : () => {
                    onChange(values.filter((entry) => entry !== value));
                  }
            }
          />
        ))}
        <input
          id={inputId}
          value={text}
          disabled={disabled}
          placeholder={values.length === 0 ? placeholder : undefined}
          aria-describedby={described === '' ? undefined : described}
          aria-invalid={marked ? true : undefined}
          onChange={(event) => {
            setText(event.target.value);
          }}
          onKeyDown={onKeyDown}
          onBlur={add}
        />
      </div>
      {error && (
        <p id={errorId} className={styles.error}>
          {error}
        </p>
      )}
    </div>
  );
}
