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
  /** On the video stage (a tile, the stage bar): the track in the stage's colours, in both themes. */
  onStage?: boolean;
  /** Options share the container's width equally. */
  fill?: boolean;
  /** Marks the group as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the group: a row's note and error. */
  describedBy?: string;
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
  onStage = false,
  fill = false,
  invalid = false,
  describedBy,
  className,
}: SegmentedControlProps<Value>) {
  const name = useId();

  return (
    <div
      role="radiogroup"
      aria-label={label}
      aria-invalid={invalid ? true : undefined}
      aria-describedby={describedBy}
      className={cx(
        styles[variant],
        onStage && styles.trackOnStage,
        fill && styles.fill,
        invalid && styles.invalid,
        className,
      )}
    >
      {options.map((option) => (
        <label
          key={option.value}
          className={cx(
            styles.item,
            option.value === value && styles.selected,
            option.disabled && styles.disabled,
          )}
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
