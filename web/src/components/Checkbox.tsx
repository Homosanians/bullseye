import { useEffect, useRef, type InputHTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './Choice.module.css';

export interface CheckboxProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> {
  label: ReactNode;
  /**
   * Shown after the label, outside it: an `InfoTip` or a `Badge`. Kept out of the label so that
   * its text is not part of the checkbox's name.
   */
  after?: ReactNode;
  /** The mixed state of a parent whose children are partly checked. */
  indeterminate?: boolean;
  /** Marks the checkbox as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the checkbox: a row's note and error. */
  describedBy?: string;
}

export function Checkbox({
  label,
  after,
  indeterminate = false,
  invalid = false,
  describedBy,
  className,
  ...rest
}: CheckboxProps) {
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (input.current) input.current.indeterminate = indeterminate;
  }, [indeterminate]);

  const box = (
    <label className={cx(styles.choice, styles.check, !after && className)}>
      <input
        ref={input}
        type="checkbox"
        aria-invalid={invalid ? true : undefined}
        aria-describedby={describedBy}
        {...rest}
      />
      <span title={typeof label === 'string' ? label : undefined}>{label}</span>
    </label>
  );
  if (!after) return box;
  return (
    <span className={cx(styles.withAfter, className)}>
      {box}
      {after}
    </span>
  );
}
