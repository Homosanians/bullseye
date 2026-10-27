import { useId, type ButtonHTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './Switch.module.css';

export interface SwitchProps extends Omit<
  ButtonHTMLAttributes<HTMLButtonElement>,
  'onChange' | 'role' | 'aria-checked'
> {
  /** The switch's name. Shown at its right unless `hideLabel`; a setting row usually hides it. */
  label: string;
  hideLabel?: boolean;
  /**
   * Shown after the label, outside it: an `InfoTip`, as `Checkbox` has it. Kept out of the label
   * so that its text is not part of the switch's name.
   */
  after?: ReactNode;
  checked: boolean;
  onChange: (checked: boolean) => void;
  /** Marks the switch as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the switch: a row's note and error. */
  describedBy?: string;
}

/**
 * The pill switch for an on/off setting that takes effect as a whole ("Keep high quality for fewer
 * days"). A button with role `switch`: Space and Enter flip it, and it reads out as on or off.
 */
export function Switch({
  label,
  hideLabel = false,
  after,
  checked,
  onChange,
  className,
  id,
  disabled,
  invalid = false,
  describedBy,
  ...rest
}: SwitchProps) {
  const generated = useId();
  const switchId = id ?? generated;
  const labelId = `${switchId}-label`;

  return (
    <span className={cx(styles.wrap, className)}>
      <button
        type="button"
        role="switch"
        id={switchId}
        aria-checked={checked}
        aria-labelledby={labelId}
        aria-invalid={invalid ? true : undefined}
        aria-describedby={describedBy}
        disabled={disabled}
        className={cx(styles.switch, checked && styles.on, invalid && styles.invalid)}
        onClick={() => {
          onChange(!checked);
        }}
        {...rest}
      >
        <span className={styles.knob} aria-hidden="true" />
      </button>
      <span id={labelId} className={hideLabel ? 'sr-only' : styles.label}>
        {label}
      </span>
      {after && <span className={styles.after}>{after}</span>}
    </span>
  );
}
