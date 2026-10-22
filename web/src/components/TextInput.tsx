import { useId, type InputHTMLAttributes, type ReactNode, type Ref } from 'react';
import { cx } from './cx';
import styles from './TextInput.module.css';

export interface TextInputProps extends InputHTMLAttributes<HTMLInputElement> {
  /** Always required: shown above the input, or read out only when `hideLabel` is set. */
  label: string;
  hideLabel?: boolean;
  /** Shown after the label, outside it: an `InfoTip` with the field's help. */
  labelAfter?: ReactNode;
  /** Filled grey (default) or white with a border. */
  variant?: 'filled' | 'outline';
  /** 4 px between label and input instead of 6 px. */
  compact?: boolean;
  /** Validation message under the input; also marks the input invalid. */
  error?: string;
  /**
   * Marks the input invalid without a message of its own, when the explanation is
   * elsewhere (point `aria-describedby` at it).
   */
  invalid?: boolean;
  /** Content after the text, inside the field: an icon or an icon button. */
  trailing?: ReactNode;
  /** The input element. */
  ref?: Ref<HTMLInputElement>;
}

export function TextInput({
  label,
  hideLabel = false,
  labelAfter,
  variant = 'filled',
  compact = false,
  error,
  invalid = false,
  trailing,
  className,
  id,
  ref,
  ...rest
}: TextInputProps) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const errorId = `${inputId}-error`;
  const marked = invalid || Boolean(error);

  return (
    <div
      className={cx(
        styles.field,
        compact && styles.compact,
        labelAfter != null && styles.hasTip,
        className,
      )}
    >
      {labelAfter && !hideLabel ? (
        <div className={styles.labelRow}>
          <label htmlFor={inputId} className={styles.label}>
            {label}
          </label>
          {labelAfter}
        </div>
      ) : (
        <label htmlFor={inputId} className={hideLabel ? 'sr-only' : styles.label}>
          {label}
        </label>
      )}
      <div
        className={cx(
          styles.input,
          variant === 'outline' && styles.outline,
          marked && styles.invalid,
        )}
      >
        <input
          ref={ref}
          id={inputId}
          aria-invalid={marked ? true : undefined}
          aria-describedby={error ? errorId : undefined}
          {...rest}
        />
        {trailing}
      </div>
      {error && (
        <p id={errorId} className={styles.error}>
          {error}
        </p>
      )}
    </div>
  );
}
