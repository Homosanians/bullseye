import { Search } from 'lucide-react';
import type { InputHTMLAttributes } from 'react';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './TextInput.module.css';

export interface SearchFieldProps extends Omit<InputHTMLAttributes<HTMLInputElement>, 'type'> {
  /** Accessible name; the field has no visible label. */
  label?: string;
}

export function SearchField({
  label = 'Search',
  placeholder = 'Search',
  className,
  ...rest
}: SearchFieldProps) {
  return (
    <div className={cx(styles.input, styles.search, className)}>
      <Icon icon={Search} className={styles.leadingIcon} />
      <input type="search" aria-label={label} placeholder={placeholder} {...rest} />
    </div>
  );
}
