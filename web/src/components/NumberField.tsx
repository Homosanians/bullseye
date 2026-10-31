import { ChevronDown, ChevronUp } from 'lucide-react';
import { useId, type InputHTMLAttributes, type Ref } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './NumberField.module.css';
import fieldStyles from './TextInput.module.css';

export interface NumberFieldProps extends Omit<
  InputHTMLAttributes<HTMLInputElement>,
  'type' | 'value' | 'onChange' | 'min' | 'max' | 'step'
> {
  /** Always required: shown above the field, or read out only when `hideLabel` is set. */
  label: string;
  hideLabel?: boolean;
  /**
   * The field is labelled by a `<label for>` elsewhere (a setting row's label column), so it
   * draws no label of its own; `label` still names the steppers. Give the field that label's `id`.
   */
  externalLabel?: boolean;
  /** The text in the field. A string, so that an empty or half-typed number is kept as typed. */
  value: string;
  onChange: (text: string) => void;
  /** Written inside the field after the number ("days", "%", "s"); part of the description. */
  unit?: string;
  min?: number;
  max?: number;
  /** The steppers' step, and the native step; `any` takes fractions. */
  step?: number | 'any';
  /** Validation message under the field; also marks it invalid. */
  error?: string;
  invalid?: boolean;
  /** Extra descriptions (a row's note). */
  describedBy?: string;
  /**
   * A step of the caller's own, tried first by the steppers and the arrow keys: true when it took
   * the step (a duration that rolls from 1 min down to 59 sec).
   */
  onStep?: (direction: 1 | -1) => boolean;
  /** Whether `onStep` goes on past `min` or `max` in that direction: the stepper then stays on there. */
  canStep?: (direction: 1 | -1) => boolean;
  ref?: Ref<HTMLInputElement>;
}

const clamp = (value: number, min?: number, max?: number) =>
  Math.min(max ?? Infinity, Math.max(min ?? -Infinity, value));

/**
 * A number with its unit inside the field and up/down steppers at the right. The input is a native
 * number field (a spinbutton: arrow keys step it); the steppers are for the pointer and are left out
 * of the Tab order, since the arrow keys do the same.
 */
export function NumberField({
  label,
  hideLabel = false,
  externalLabel = false,
  value,
  onChange,
  unit,
  min,
  max,
  step = 1,
  error,
  invalid = false,
  describedBy,
  className,
  id,
  disabled,
  onStep,
  canStep,
  onKeyDown,
  ref,
  ...rest
}: NumberFieldProps) {
  const generated = useId();
  const inputId = id ?? generated;
  const errorId = `${inputId}-error`;
  const unitId = `${inputId}-unit`;
  const marked = invalid || Boolean(error);
  const by = step === 'any' ? 1 : step;

  function stepBy(direction: 1 | -1) {
    if (onStep?.(direction)) return;
    const current = Number(value);
    const start = value.trim() === '' || !Number.isFinite(current) ? (min ?? 0) : current;
    const next = clamp(start + direction * by, min, max);
    // Float steps keep their decimals short: 0.1 + 0.2 is 0.3.
    onChange(String(Math.round(next * 1e6) / 1e6));
  }

  const description = [unit ? unitId : null, error ? errorId : null, describedBy ?? null]
    .filter(Boolean)
    .join(' ');

  return (
    <div className={cx(fieldStyles.field, className)}>
      {!externalLabel && (
        <label htmlFor={inputId} className={hideLabel ? 'sr-only' : fieldStyles.label}>
          {label}
        </label>
      )}
      <div className={cx(fieldStyles.input, styles.number, marked && fieldStyles.invalid)}>
        <input
          ref={ref}
          id={inputId}
          type="number"
          inputMode={step === 'any' ? 'decimal' : 'numeric'}
          min={min}
          max={max}
          step={step}
          value={value}
          disabled={disabled}
          aria-invalid={marked ? true : undefined}
          aria-describedby={description || undefined}
          onChange={(event) => {
            onChange(event.target.value);
          }}
          onKeyDown={(event) => {
            onKeyDown?.(event);
            if (event.defaultPrevented || !onStep) return;
            const direction = event.key === 'ArrowUp' ? 1 : event.key === 'ArrowDown' ? -1 : 0;
            if (direction !== 0 && onStep(direction)) event.preventDefault();
          }}
          {...rest}
        />
        {unit && (
          <span id={unitId} className={styles.unit}>
            {unit}
          </span>
        )}
        <span className={styles.steppers}>
          <button
            type="button"
            tabIndex={-1}
            aria-label={`Increase ${label}`}
            className={styles.stepper}
            disabled={
              disabled || (max !== undefined && Number(value) >= max && canStep?.(1) !== true)
            }
            onClick={() => {
              stepBy(1);
            }}
          >
            <Icon icon={ChevronUp} size="xs" />
          </button>
          <button
            type="button"
            tabIndex={-1}
            aria-label={`Decrease ${label}`}
            className={styles.stepper}
            disabled={
              disabled || (min !== undefined && Number(value) <= min && canStep?.(-1) !== true)
            }
            onClick={() => {
              stepBy(-1);
            }}
          >
            <Icon icon={ChevronDown} size="xs" />
          </button>
        </span>
      </div>
      {error && (
        <p id={errorId} className={fieldStyles.error}>
          {error}
        </p>
      )}
    </div>
  );
}
