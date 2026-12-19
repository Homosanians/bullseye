import { useId, type ReactNode } from 'react';
import { cx } from './cx';
import styles from './SegmentedControl.module.css';
import { SAVE_FAILED_CLASS, saveFailureProps, type SaveFailure } from './saveFailure';
import { StatusDot } from './StatusDot';

export interface SegmentedOption<Value extends string> {
  value: Value;
  label: ReactNode;
  /** Names an option whose label is only an icon. */
  ariaLabel?: string;
  disabled?: boolean;
  /** A small warning dot in the option's corner: the choice stands but is not met (a stream that fell back). */
  mark?: boolean;
  /** The option's tooltip. */
  title?: string;
  /** Said with the option by assistive technology: why it carries its mark. */
  description?: string;
}

export interface SegmentedControlProps<Value extends string> {
  /** Names the group for assistive technology. */
  label: string;
  options: readonly SegmentedOption<Value>[];
  value: Value;
  onChange: (value: Value) => void;
  /** The selected option picked again (a click, or Space on it): a retry of the choice. */
  onReselect?: (value: Value) => void;
  /** Fills the container's width: each option starts from its own width and shares the rest. */
  fill?: boolean;
  /**
   * Short of room even for its words, the choices take a second line inside the track: for a set that
   * a narrow column cannot hold (the retention presets with Global on a phone). A setting row needs no
   * `wrap`: its choice opens a sheet instead.
   */
  wrap?: boolean;
  /** Marks the group as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the group: a row's note and error. */
  describedBy?: string;
  /**
   * Its own save failed (README rule 23): the error ring for --motion-save-failed, the reason as
   * its tooltip and description (`useSaveFailures`).
   */
  saveFailure?: SaveFailure | null;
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
  onReselect,
  fill = false,
  wrap = false,
  invalid = false,
  describedBy,
  saveFailure = null,
  className,
}: SegmentedControlProps<Value>) {
  const marked = invalid || saveFailure !== null;
  const name = useId();
  const whyOf = (option: SegmentedOption<Value>) => `${name}-${option.value}-why`;

  return (
    <div
      role="radiogroup"
      aria-label={label}
      aria-invalid={marked ? true : undefined}
      aria-describedby={describedBy}
      {...saveFailureProps(saveFailure)}
      className={cx(
        // One look everywhere: a grey track, the chosen option a raised pill.
        styles.track,
        fill && styles.fill,
        wrap && styles.wrap,
        marked && styles.invalid,
        saveFailure && SAVE_FAILED_CLASS,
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
          title={option.title}
        >
          <input
            type="radio"
            className="sr-only"
            name={name}
            value={option.value}
            aria-label={option.ariaLabel}
            aria-describedby={option.description ? whyOf(option) : undefined}
            disabled={option.disabled}
            checked={option.value === value}
            onChange={() => {
              onChange(option.value);
            }}
            onClick={() => {
              // A checked radio fires no change when picked again: its click is the retry.
              if (option.value === value) onReselect?.(option.value);
            }}
          />
          {option.label}
          {option.mark && <StatusDot tone="warning" className={styles.mark} />}
        </label>
      ))}
      {/* Outside the labels, so that the reason describes an option without joining its name. */}
      {options.map(
        (option) =>
          option.description && (
            <span key={option.value} id={whyOf(option)} className="sr-only">
              {option.description}
            </span>
          ),
      )}
    </div>
  );
}
