import { useId, type ButtonHTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import { SAVE_FAILED_CLASS, saveFailureProps, type SaveFailure } from './saveFailure';
import styles from './Switch.module.css';

export interface SwitchProps extends Omit<
  ButtonHTMLAttributes<HTMLButtonElement>,
  'onChange' | 'role' | 'aria-checked'
> {
  /** The switch's name. Shown beside it unless `hideLabel`; a setting row usually hides it. */
  label: string;
  hideLabel?: boolean;
  /**
   * Where the shown label sits. `end` (the default): the switch, then its label. `start`: the label
   * and its `after` on the left, the switch at the right end of the line, as a setting row has it
   * (a panel of options, such as Live's View options).
   */
  labelPlacement?: 'start' | 'end';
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
  /**
   * Its own save failed (README rule 23): the error ring for --motion-save-failed, the reason as
   * its tooltip and description (`useSaveFailures`).
   */
  saveFailure?: SaveFailure | null;
}

/**
 * The pill switch for an on/off setting that takes effect as a whole ("Keep high quality for fewer
 * days"). A button with role `switch`: Space and Enter flip it, and it reads out as on or off.
 */
export function Switch({
  label,
  hideLabel = false,
  labelPlacement = 'end',
  after,
  checked,
  onChange,
  className,
  id,
  disabled,
  invalid = false,
  describedBy,
  saveFailure = null,
  ...rest
}: SwitchProps) {
  const marked = invalid || saveFailure !== null;
  const generated = useId();
  const switchId = id ?? generated;
  const labelId = `${switchId}-label`;
  const start = labelPlacement === 'start';

  const button = (
    <button
      type="button"
      role="switch"
      id={switchId}
      aria-checked={checked}
      aria-labelledby={labelId}
      aria-invalid={marked ? true : undefined}
      aria-describedby={describedBy}
      disabled={disabled}
      {...saveFailureProps(saveFailure)}
      className={cx(
        styles.switch,
        checked && styles.on,
        marked && styles.invalid,
        saveFailure && SAVE_FAILED_CLASS,
      )}
      onClick={() => {
        onChange(!checked);
      }}
      {...rest}
    >
      <span className={styles.knob} aria-hidden="true" />
    </button>
  );
  // Label first in the DOM too, so that the (i) comes before the switch from the keyboard as well.
  return (
    <span className={cx(styles.wrap, start && styles.start, className)}>
      {!start && button}
      <span id={labelId} className={hideLabel ? 'sr-only' : styles.label}>
        {label}
      </span>
      {after && <span className={styles.after}>{after}</span>}
      {start && button}
    </span>
  );
}
