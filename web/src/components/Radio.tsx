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
  options: readonly { value: Value; label: ReactNode; disabled?: boolean }[];
  value: Value;
  onChange: (value: Value) => void;
  name?: string;
}

/** A row of radio options, 16 px apart. Arrow keys move the choice, as in any radio group. */
export function RadioGroup<Value extends string>({
  label,
  options,
  value,
  onChange,
  name,
}: RadioGroupProps<Value>) {
  const generatedName = useId();

  return (
    <div role="radiogroup" aria-label={label} className={styles.optionRow}>
      {options.map((option) => (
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
      ))}
    </div>
  );
}
