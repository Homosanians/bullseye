import { useId, type InputHTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './Choice.module.css';

export interface RadioProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> {
  label: ReactNode;
  /**
   * A short tag after the words, inside the label so it is read with them and never cut off by
   * them (a jurisdiction preset's "Unverified"): a `Badge`.
   */
  badge?: ReactNode;
}

export function Radio({ label, badge, className, ...rest }: RadioProps) {
  return (
    <label className={cx(styles.choice, styles.radio, className)}>
      <input type="radio" {...rest} />
      <span>{label}</span>
      {badge}
    </label>
  );
}

export interface RadioGroupProps<Value extends string> {
  /** Names the group for assistive technology... */
  label: string;
  /** ...unless a text on screen names it (a settings row's label): its id, the group's one name. */
  labelledBy?: string;
  /**
   * `after`: beside the option, outside its label (an (i) about that option), kept on the option's
   * line. `badge`: a tag inside the label, after its words (`Radio`).
   */
  options: readonly {
    value: Value;
    label: ReactNode;
    disabled?: boolean;
    after?: ReactNode;
    badge?: ReactNode;
  }[];
  value: Value;
  onChange: (value: Value) => void;
  name?: string;
  /** Marks the group as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the group: a row's note and error. */
  describedBy?: string;
}

/**
 * Whether a radio list stacks one choice per line (the layout must not depend on
 * how long the labels happen to be). Only two short choices (two words or fewer each, no (i)) sit
 * side by side; three or more, a longer label, or any (i) always stack.
 */
export function radiosStack(options: readonly { label: ReactNode; after?: ReactNode }[]): boolean {
  return (
    options.length > 2 ||
    options.some(
      (option) =>
        option.after !== undefined ||
        typeof option.label !== 'string' ||
        option.label.trim().split(/\s+/).length > 2,
    )
  );
}

/**
 * Radio options, arrow keys moving the choice as in any radio group: two short ones on one line,
 * 16 px apart; any other list one per line (`radiosStack`).
 */
export function RadioGroup<Value extends string>({
  label,
  labelledBy,
  options,
  value,
  onChange,
  name,
  invalid = false,
  describedBy,
}: RadioGroupProps<Value>) {
  const generatedName = useId();

  return (
    <div
      role="radiogroup"
      aria-label={labelledBy === undefined ? label : undefined}
      aria-labelledby={labelledBy}
      aria-invalid={invalid ? true : undefined}
      aria-describedby={describedBy}
      className={radiosStack(options) ? styles.optionColumn : styles.optionRow}
    >
      {options.map((option) => {
        const radio = (
          <Radio
            key={option.value}
            name={name ?? generatedName}
            value={option.value}
            label={option.label}
            badge={option.badge}
            disabled={option.disabled}
            checked={option.value === value}
            onChange={() => {
              onChange(option.value);
            }}
          />
        );
        return option.after === undefined ? (
          radio
        ) : (
          <span key={option.value} className={styles.optionWithInfo}>
            {radio}
            {option.after}
          </span>
        );
      })}
    </div>
  );
}
