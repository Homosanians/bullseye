import { ChevronDown, type LucideIcon } from 'lucide-react';
import { useId, type SelectHTMLAttributes } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './Select.module.css';
import fieldStyles from './TextInput.module.css';

export interface SelectOption {
  value: string;
  label: string;
}

export interface SelectProps extends SelectHTMLAttributes<HTMLSelectElement> {
  label: string;
  hideLabel?: boolean;
  options: readonly SelectOption[];
  /** White with a border (default) or filled grey. */
  variant?: 'outline' | 'filled';
  /** A 16 px icon before the value, such as a magnifier on a long list of choices. */
  leadingIcon?: LucideIcon;
  /** Marks the select as refused (a setting row's error). */
  invalid?: boolean;
  /** Ids of the texts that describe the select: a row's note and error. */
  describedBy?: string;
}

/**
 * A native select with the design system's closed state. The open list is not
 * visible in any reference frame, so it is left to the browser.
 */
export function Select({
  label,
  hideLabel = false,
  options,
  variant = 'outline',
  leadingIcon,
  invalid = false,
  describedBy,
  className,
  id,
  ...rest
}: SelectProps) {
  const generatedId = useId();
  const selectId = id ?? generatedId;

  return (
    <div className={cx(fieldStyles.field, className)}>
      <label htmlFor={selectId} className={hideLabel ? 'sr-only' : fieldStyles.label}>
        {label}
      </label>
      <div
        className={cx(
          styles.select,
          variant === 'filled' && styles.filled,
          leadingIcon && styles.withLeading,
          invalid && fieldStyles.invalid,
        )}
      >
        {leadingIcon && <Icon icon={leadingIcon} size="sm" className={styles.leading} />}
        <select
          id={selectId}
          aria-invalid={invalid ? true : undefined}
          aria-describedby={describedBy}
          {...rest}
        >
          {options.map((option) => (
            <option key={option.value} value={option.value}>
              {option.label}
            </option>
          ))}
        </select>
        <Icon icon={ChevronDown} size="sm" className={styles.chevron} />
      </div>
    </div>
  );
}
