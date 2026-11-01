import { useId, type InputHTMLAttributes, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './Choice.module.css';

export interface RadioProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> {
  label: ReactNode;
}

export function Radio({ label, className, ...rest }: RadioProps) {
  return (
    <label className={cx(styles.choice, styles.radio, className)}>
      <input type="radio" {...rest} />
      <span>{label}</span>
    </label>
  );
}

export interface RadioGroupProps<Value extends string> {
  /** Names the group for assistive technology. */
  label: string;
  /** `after`: beside the option, outside its label (an (i) about that option), kept on the option's line. */
  options: readonly { value: Value; label: ReactNode; disabled?: boolean; after?: ReactNode }[];
  value: Value;
  onChange: (value: Value) => void;
  name?: string;
  /** Marks the group as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the group: a row's note and error. */
  describedBy?: string;
}

/** A row of radio options, 16 px apart. Arrow keys move the choice, as in any radio group. */
export function RadioGroup<Value extends string>({
  label,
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
      aria-label={label}
      aria-invalid={invalid ? true : undefined}
      aria-describedby={describedBy}
      className={styles.optionRow}
    >
      {options.map((option) => {
        const radio = (
          <Radio
            key={option.value}
            name={name ?? generatedName}
            value={option.value}
            label={option.label}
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
