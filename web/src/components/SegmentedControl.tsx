import { useId, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './SegmentedControl.module.css';

export interface SegmentedOption<Value extends string> {
  value: Value;
  label: ReactNode;
  /** Names an option whose label is only an icon. */
  ariaLabel?: string;
  disabled?: boolean;
}

export interface SegmentedControlProps<Value extends string> {
  /** Names the group for assistive technology. */
  label: string;
  options: readonly SegmentedOption<Value>[];
  value: Value;
  onChange: (value: Value) => void;
  /** `outline`: bordered box with dividers. `track`: grey track with a white selected pill. */
  variant?: 'outline' | 'track';
  /** Options share the container's width equally. */
  fill?: boolean;
  className?: string;
}

/**
 * One choice out of a few, shown side by side. Built on a radio group, so Tab
 * reaches the selected option and the arrow keys move the choice.
 */
export function SegmentedControl<Value extends string>({
  label,
  options,
  value,
  onChange,
  variant = 'outline',
  fill = false,
  className,
}: SegmentedControlProps<Value>) {
  const name = useId();

  return (
    <div
      role="radiogroup"
      aria-label={label}
      className={cx(styles[variant], fill && styles.fill, className)}
    >
      {options.map((option) => (
        <label
          key={option.value}
          className={cx(styles.item, option.value === value && styles.selected)}
        >
          <input
            type="radio"
            className="sr-only"
            name={name}
            value={option.value}
            aria-label={option.ariaLabel}
            disabled={option.disabled}
            checked={option.value === value}
            onChange={() => {
              onChange(option.value);
            }}
          />
          {option.label}
        </label>
      ))}
    </div>
  );
}
