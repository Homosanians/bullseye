import { useId, type InputHTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './TextInput.module.css';

export interface TextInputProps extends InputHTMLAttributes<HTMLInputElement> {
  /** Always required: shown above the input, or read out only when `hideLabel` is set. */
  label: string;
  hideLabel?: boolean;
  /** Filled grey (default) or white with a border. */
  variant?: 'filled' | 'outline';
  /** 4 px between label and input instead of 6 px. */
  compact?: boolean;
  /** Validation message; also marks the input invalid. */
  error?: string;
  /** Content after the text, inside the field: an icon or an icon button. */
  trailing?: ReactNode;
}

export function TextInput({
  label,
  hideLabel = false,
  variant = 'filled',
  compact = false,
  error,
  trailing,
  className,
  id,
  ...rest
}: TextInputProps) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const errorId = `${inputId}-error`;

  return (
    <div className={cx(styles.field, compact && styles.compact, className)}>
      <label htmlFor={inputId} className={hideLabel ? 'sr-only' : styles.label}>
        {label}
      </label>
      <div
        className={cx(
          styles.input,
          variant === 'outline' && styles.outline,
          error && styles.invalid,
        )}
      >
        <input
          id={inputId}
          aria-invalid={error ? true : undefined}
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
